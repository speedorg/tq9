using System.Security.Cryptography;
using System.Text;
using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Seats;
using Online.Shell;
using Online.Travel;

namespace Online.Deletion;

public sealed record ForgetEntry(Guid Account, byte[][] Hashes, DateTimeOffset Keep, Known[] Known, string? By, long Deletion = 0);
/// <summary>He asked, and has until this day to take it back. All that his going needs is in here, for a restore may forget his account.</summary>
public sealed record LockEntry(Guid Account, long Deletion, DateTimeOffset Due, byte[][] Hashes, Known[] Known);
public sealed record StayEntry(Guid Account, long Deletion, Known[] Known, string? By);
/// <summary>The number one community knew him by.</summary>
public sealed record Known(Guid Community, Guid Person);

/// <summary>The only place that knows every module. A new module adds one line here.</summary>
public sealed class Forgetting(Accounts accounts, Places places, Passes passes, Cases cases, Trips trips, Codes seats, DoorSettings set)
{
    /// <summary>In whole numbers that every JSON reader keeps exact; it cannot be guessed, for whoever knows it gets our last word (DEL-9).</summary>
    static long Number(Tx t) => (BitConverter.ToInt64(t.Chance.Bytes(8)) & (1L << 53) - 1) | 1;
    static Known[] Of(Leaving d) => [.. d.Communities.Zip(d.Persons, (c, p) => new Known(c, p))];
    async Task<Known[]> KnownTo(Tx t, Guid account) => [.. (await passes.CardsOf(t, account)).Select(c => new Known(c.Community, c.Person))];

    /// <summary>He asked already: the same number and day again. This very request also when he has taken it back since: a late letter is no new wish.</summary>
    public async Task<DeleteAnswer?> Asked(Tx t, Guid account, Guid request)
    {
        var d = await accounts.Leaving(t, account);
        if (!await t.Did(request, "lock", "account", account))
        {
            if (d == null) return null;
            // this request asked for the same wish: written down too, or it would be a new one when it comes once more after he took it back
            await t.Journal("lock", new LockEntry(account, d.Id, d.Due, d.Hashes, Of(d)), request); return new(d.Id.ToString(), d.Due);
        }
        var (id, due) = await t.One<(long, DateTimeOffset)>("select (body ->> 'deletion')::bigint, (body ->> 'due')::timestamptz from shell.journal where id = @request", new { request }); return new(id.ToString(), d?.Id == id ? d.Due : due);
    }
    /// <summary>DEL-7: from now on nothing of him works, and nothing is lost yet. The account must be held alone by the caller.</summary>
    public async Task<DeleteAnswer> Lock(Tx t, Guid account, Guid request)
    {
        var n = Number(t); if (set.DeletionDays == 0) { await Forget(t, account, number: n); return new(n.ToString(), t.Now); }
        if (await places.LivingOf(t, account) is { Count: > 0 } own) throw new Refuse(Refusals.OwnsCommunity, 409) { Which = own.ToArray() };
        var e = new LockEntry(account, n, t.Now.AddDays(set.DeletionDays), (await accounts.Hashes(t, account)).ToArray(), await KnownTo(t, account));
        await t.Journal("lock", e, request); await Set(t, e); return new(n.ToString(), e.Due);
    }
    /// <summary>He changed his mind about this deletion. If none is open he stays anyway, but after a lost journal a community may still hold him for it: so it hears the word in any case.</summary>
    public async Task Stay(Tx t, Guid account, string number, string? by = null)
    {
        if (!long.TryParse(number, out var n) || n <= 0) throw new Refuse(Refusals.BadRequest);
        var there = await accounts.Take(t, account) != null; var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"stay {account} {n}"))[..16]);
        // another one is open: "yes" would sound as if that one were over. And a number that belongs to somebody else is not his to say a word about
        var d = await accounts.Leaving(t, account); if (d != null && d.Id != n) throw new Refuse(Refusals.NoSuchDeletion, 404) { Case = d.Id.ToString() };
        if (await t.Did(id, "stay", "account", account)) return;
        if (d == null && (!there || await places.OfAnother(t, n, [.. (await KnownTo(t, account)).Select(k => k.Person)]))) throw new Refuse(Refusals.NoSuchDeletion, 404);
        var e = new StayEntry(account, n, d == null ? await KnownTo(t, account) : Of(d), by); await t.Journal("stay", e, id); await Set(t, e);
    }
    /// <summary>DEL-8: his days are over. One person each time, any of them, so that one who cannot go stops nobody else; false = nobody is left.</summary>
    public async Task<bool> Due(Tx t)
    {
        if (await accounts.Over(t) is not { } account) return false;
        await accounts.Reach(t, account);
        // read again now that he is held: he may have taken it back a moment ago
        if (await accounts.Leaving(t, account) is not { } d || d.Due > t.Now) return true;
        if (await Forget(t, account, close: true)) return true;
        // a restore forgot his account, not his wish
        foreach (var one in await places.LivingOf(t, account)) await places.Shut(t, Guid.Parse(one));
        var e = new ForgetEntry(account, d.Hashes, t.Now + Accounts.KeepAfterDeletion, [.. Of(d).Union(await KnownTo(t, account))], null, d.Id); await t.Journal("forget", e); await Set(t, e); return true;
    }
    public Task JournalLost(Tx t) => accounts.Longer(t, t.Now.AddDays(set.DeletionDays));
    public async Task Set(Tx t, LockEntry e)
    {
        // Each request has a journal entry, but only the first one locked him.
        if (t.Replaying && (await accounts.Leaving(t, e.Account))?.Id == e.Deletion) return;
        // a restore may have forgotten him: he comes back under his own number, there too, else he could not take it back
        if (t.Replaying) { foreach (var hash in e.Hashes) await accounts.SetBuyer(t, new(e.Account, hash)); foreach (var k in e.Known) await passes.Keep(t, k.Community, e.Account, k.Person); }
        await accounts.Leaves(t, new() { Account = e.Account, Id = e.Deletion, Due = e.Due, Hashes = e.Hashes, Communities = [.. e.Known.Select(k => k.Community)], Persons = [.. e.Known.Select(k => k.Person)] });
        await Tell(t, e.Known, NewsKinds.Locked, e.Deletion);
    }
    public async Task Set(Tx t, StayEntry e)
    {
        await accounts.Stays(t, e.Account, e.Deletion); await Tell(t, e.Known, NewsKinds.Stays, e.Deletion);
    }
    async Task Tell(Tx t, Known[] known, string kind, long deletion) { foreach (var k in known.OrderBy(k => k.Community)) await places.Tell(t, k.Community, kind, k.Person, null, deletion); }

    /// <summary>The account must be held alone by the caller. False = he is gone already: yes again (DEL-4).</summary>
    /// <param name="close">Staff delete also somebody who owns communities (he may be banned and cannot close them himself): they close first.</param>
    public async Task<bool> Forget(Tx t, Guid account, bool close = false, string? by = null, long? number = null)
    {
        if (await accounts.Take(t, account) == null) return false;
        if (await places.LivingOf(t, account) is { Count: > 0 } own)
        {
            if (!close) throw new Refuse(Refusals.OwnsCommunity, 409) { Which = own.ToArray() };
            foreach (var one in own) await places.Shut(t, Guid.Parse(one));
        }
        var had = await accounts.Leaving(t, account);
        var e = new ForgetEntry(account, (await accounts.Hashes(t, account)).ToArray(), t.Now + Accounts.KeepAfterDeletion, [.. (await KnownTo(t, account)).Union(had == null ? [] : Of(had))], by, number ?? had?.Id ?? Number(t));
        await t.Journal("forget", e); await Set(t, e); return true;
    }
    /// <summary>A restore forgot his account but kept the number for one who paid: this must go too, else he comes back with it.</summary>
    public async Task<bool> Rest(Tx t, Guid account, string? by = null)
    {
        // his logins are held: now he cannot come back while we look. If he came back just before, he is deleted like anybody else
        await accounts.Reach(t, account); if (await Forget(t, account, close: true, by: by)) return true;
        var hashes = await t.Many<byte[]>("select hash from door.buyer where account = @account", new { account }); if (hashes.Count == 0) return false;
        foreach (var one in await places.LivingOf(t, account)) await places.Shut(t, Guid.Parse(one));
        var had = await accounts.Leaving(t, account);
        var e = new ForgetEntry(account, [.. hashes], t.Now + Accounts.KeepAfterDeletion, [.. (await KnownTo(t, account)).Union(had == null ? [] : Of(had))], by, had?.Id ?? Number(t)); await t.Journal("forget", e); await Set(t, e); return true;
    }
    public async Task Set(Tx t, ForgetEntry e)
    {
        // out of the act, not out of our tables: an older copy may not know a number that a community already has
        await Tell(t, e.Known, NewsKinds.Gone, e.Deletion);
        await trips.Forget(t, e.Account); await places.Disown(t, e.Account);
        await passes.Forget(t, e.Account);
        await cases.Forget(t, e.Account);
        await seats.Forget(t, e.Account);
        await accounts.Forget(t, e.Account, e.Hashes, e.Keep);
    }
}
