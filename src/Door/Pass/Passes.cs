using System.Security.Cryptography;
using Npgsql;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Shell;

namespace Online.Pass;

public sealed class Passes(Places places, KeyFolder folder, Settings set)
{
    public static readonly TimeSpan Life = TimeSpan.FromHours(72);
    sealed record Ring(string Kid, ECDsa Key);
    volatile Ring? ring;
    volatile PassKey[]? known;
    public bool Ready => ring != null;
    /// <summary>All keys of the database, also when none of them can sign here. Not read yet is not "there are none".</summary>
    public PassKey[] Keys => known ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };

    /// <summary>The person's number in this community: made once, random, for ever (PASS-1). The account is held, so a ban waits for us or we for it (PASS-6).</summary>
    public async Task<Guid> Card(Tx t, Caller me, PassAsk a)
    {
        using (var k = Paper.PublicKey(a.PlayerKey ?? "")) if (k == null) throw new Refuse(Refusals.BadKey);
        if (!Guid.TryParse(a.Community, out var community) || !await places.Open(t, community)) throw new Refuse(Refusals.NoSuchCommunity, 404);
        var key = SHA256.HashData(Paper.Bytes(a.PlayerKey!)!);
        if (await t.One<(Guid Person, byte[] Key)?>("select person, player_key from pass.card where community = @community and account = @Account", new { community, me.Account }) is { } had
            && had.Key.AsSpan().SequenceEqual(key)) return had.Person;
        var mine = await t.One<Guid>("""
            insert into pass.card (community, account, person, player_key, made) values (@community, @Account, coalesce((select k.person from pass.kept k where k.community = @community and k.account = @Account), @person), @key, @Now)
            on conflict (community, account) do update set player_key = @key returning person
            """, new { community, me.Account, person = t.Chance.Id(), key, t.Now });
        // every key he ever showed: passes with an older one are still good for 72 hours
        await t.Do("insert into pass.player_key (hash, person) values (@key, @mine) on conflict do nothing", new { key, mine });
        return await t.One<Guid>("select person from pass.player_key where hash = @key", new { key }) == mine ? mine : throw new Refuse(Refusals.KeyUsedElsewhere, 409);
    }
    /// <summary>Signed after the commit: no row is held while we calculate.</summary>
    public PassAnswer Sign(PassAsk a, Guid person, long life, DateTimeOffset now, Chance chance)
    {
        var r = ring ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
        var until = now + Life;
        var body = new PassBody(set.World, Guid.Parse(a.Community).ToString(), person.ToString(), now.ToUnixTimeSeconds(), until.ToUnixTimeSeconds(), chance.Id().ToString("N"), life, a.PlayerKey);
        lock (r) return new(Paper.Write(body, r.Kid, r.Key), person.ToString(), until);
    }

    const string Cards = "(select community, account, person from pass.card union select community, account, person from pass.kept)";
    /// <summary>Every community that knows him, also those of which only the journal still knows.</summary>
    public Task<List<(Guid Community, Guid Person)>> CardsOf(Tx t, Guid account) =>
        t.Many<(Guid, Guid)>($"select community, person from {Cards} c where account = @account order by community", new { account });
    /// <summary>Who are these, as this community knows them? Whoever is missing in the answer has no card there or is gone.</summary>
    public async Task<Dictionary<Guid, Guid>> Who(Tx t, Guid community, Guid[] people) =>
        (await t.Many<(Guid Person, Guid Account)>($"select person, account from {Cards} c where community = @community and person = any(@people)", new { community, people })).ToDictionary(r => r.Person, r => r.Account);
    /// <summary>The other way round.</summary>
    public async Task<Dictionary<Guid, Guid>> As(Tx t, Guid community, Guid[] accounts) =>
        (await t.Many<(Guid Account, Guid Person)>($"select account, person from {Cards} c where community = @community and account = any(@accounts)", new { community, accounts })).ToDictionary(r => r.Account, r => r.Person);
    /// <summary>From the journal: under this number the community knows him, also if the card is younger than the copy.</summary>
    public Task Keep(Tx t, Guid community, Guid account, Guid person) => person == Guid.Empty ? Task.CompletedTask : t.Do("insert into pass.kept (community, account, person) select @community, @account, @person where not exists (select from pass.card where community = @community and account = @account) on conflict do nothing", new { community, account, person });
    public async Task Tell(Tx t, Guid account, string kind, DateTimeOffset? until)
    {
        foreach (var (community, person) in await CardsOf(t, account)) await places.Tell(t, community, kind, person, until);
    }
    public async Task Forget(Tx t, Guid account)
    {
        await t.Do("delete from pass.player_key where person in (select person from pass.card where account = @account)", new { account });
        await t.Do("delete from pass.card where account = @account", new { account }); await t.Do("delete from pass.kept where account = @account", new { account });
    }

    /// <summary>All valid keys are public; the newest one whose private half lies in our folder signs (PASS-9).</summary>
    public async Task LoadKeys(Tx t)
    {
        var all = (await t.Many<(string Kid, byte[] Public, DateTimeOffset? Withdrawn)>("select kid, public, withdrawn_at from pass.key order by made desc"))
            .Select(k => new PassKey(k.Kid, Paper.Text(k.Public), k.Withdrawn != null)).ToArray();
        if (known == null || !known.SequenceEqual(all)) known = all;
        foreach (var k in all.Where(k => !k.Withdrawn))
        {
            if (ring?.Kid == k.Kid) return;
            if (folder.Pem("pass-" + k.Kid + ".pem") is { } pem) { ring = new(k.Kid, pem); return; }
        }
        ring = null;
    }
    /// <summary>After a restore: a key made since the copy lies in the folder, but the database does not know it. Only the owner of the tables may do this.</summary>
    public async Task Find(Tx t)
    {
        foreach (var f in Directory.GetFiles(folder.Folder, "pass-*.pem"))
            if (folder.Pem(Path.GetFileName(f)) is { } k)
                using (k) await t.Do("insert into pass.key (kid, public, made) values (@kid, @open, @Now) on conflict do nothing", new { kid = Path.GetFileNameWithoutExtension(f)[5..], open = k.ExportSubjectPublicKeyInfo(), t.Now });
    }
    public async Task<Yes> Withdraw(Tx t, string kid, string by)
    {
        if (await t.One<(string Kid, bool Dead)?>("select kid, withdrawn_at is not null from pass.key where kid = @kid", new { kid }) is not { } k) throw new Refuse(Refusals.BadRequest, 404);
        if (k.Dead) return new();
        await t.Journal("withdraw", new { kid, by });
        await SetWithdrawn(t, kid); return new();
    }
    public Task SetWithdrawn(Tx t, string kid) => t.Do("update pass.key set withdrawn_at = @Now where kid = @kid and withdrawn_at is null", new { kid, t.Now });
}
