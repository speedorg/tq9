using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;
using Online.Travel;

namespace Online.Deletion;

public sealed record ForgetEntry(Guid Account, byte[][] Hashes, DateTimeOffset Keep, Known[] Known, string? By);
/// <summary>The number one community knew him by.</summary>
public sealed record Known(Guid Community, Guid Person);

/// <summary>The only place that knows every module. A new module adds one line here.</summary>
public sealed class Forgetting(Accounts accounts, Places places, Passes passes, Cases cases, Trips trips)
{
    /// <summary>The account must be held alone by the caller. False = he is gone already: yes again (DEL-4).</summary>
    /// <param name="close">Staff delete also somebody who owns communities (he may be banned and cannot close them himself): they close first.</param>
    public async Task<bool> Forget(Tx t, Guid account, bool close = false, string? by = null)
    {
        if (await accounts.Take(t, account) == null) return false;
        if (await places.LivingOf(t, account) is { Count: > 0 } own)
        {
            if (!close) throw new Refuse(Refusals.OwnsCommunity, 409) { Which = own.ToArray() };
            foreach (var one in own) await places.Shut(t, Guid.Parse(one));
        }
        var e = new ForgetEntry(account, (await accounts.Hashes(t, account)).ToArray(), t.Now + Accounts.KeepAfterDeletion, (await passes.CardsOf(t, account)).Select(c => new Known(c.Community, c.Person)).ToArray(), by);
        await t.Journal("forget", e); await Set(t, e); return true;
    }
    /// <summary>A restore forgot his account but kept the number for one who paid: this must go too, else he comes back with it.</summary>
    public async Task<bool> Rest(Tx t, Guid account, string? by = null)
    {
        // his logins are held: now he cannot come back while we look. If he came back just before, he is deleted like anybody else
        await accounts.Reach(t, account); if (await Forget(t, account, close: true, by: by)) return true;
        var hashes = await t.Many<byte[]>("select hash from door.buyer where account = @account", new { account }); if (hashes.Count == 0) return false;
        foreach (var one in await places.LivingOf(t, account)) await places.Shut(t, Guid.Parse(one));
        var e = new ForgetEntry(account, [.. hashes], t.Now + Accounts.KeepAfterDeletion, [.. (await passes.CardsOf(t, account)).Select(c => new Known(c.Community, c.Person))], by); await t.Journal("forget", e); await Set(t, e); return true;
    }
    public async Task Set(Tx t, ForgetEntry e)
    {
        // out of the act, not out of our tables: an older copy may not know a number that a community already has
        foreach (var k in e.Known.OrderBy(k => k.Community)) await places.Tell(t, k.Community, NewsKinds.Gone, k.Person, null);
        await trips.Forget(t, e.Account); await places.Disown(t, e.Account);
        await passes.Forget(t, e.Account);
        await cases.Forget(t, e.Account);
        await accounts.Forget(t, e.Account, e.Hashes, e.Keep);
    }
}
