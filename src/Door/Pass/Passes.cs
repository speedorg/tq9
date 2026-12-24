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
    sealed record Ring(PassKey[] All, string Kid, ECDsa Key);
    volatile Ring? ring;
    public PassKey[] Keys => ring?.All ?? [];

    /// <summary>The person's number in this community: made once, random, for ever (PASS-1). The account is held, so a ban waits for us or we for it (PASS-6).</summary>
    public async Task<Guid> Card(Tx t, Caller me, PassAsk a)
    {
        using (var k = Paper.PublicKey(a.PlayerKey ?? "")) if (k == null) throw new Refuse(Refusals.BadKey);
        if (!Guid.TryParse(a.Community, out var community) || !await places.Open(t, community)) throw new Refuse(Refusals.NoSuchCommunity, 404);
        var key = SHA256.HashData(Paper.Bytes(a.PlayerKey!)!);
        if (await t.One<(Guid Person, byte[] Key)?>("select person, player_key from pass.card where community = @community and account = @Account", new { community, me.Account }) is { } had
            && had.Key.AsSpan().SequenceEqual(key)) return had.Person;
        try
        {
            return await t.One<Guid>("""
                insert into pass.card (community, account, person, player_key, made) values (@community, @Account, @person, @key, @Now)
                on conflict (community, account) do update set player_key = @key returning person
                """, new { community, me.Account, person = t.Chance.Id(), key, t.Now });
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { throw new Refuse(Refusals.KeyUsedElsewhere, 409); }
    }
    /// <summary>Signed after the commit: no row is held while we calculate.</summary>
    public PassAnswer Sign(PassAsk a, Guid person, long life, DateTimeOffset now, Chance chance)
    {
        var r = ring ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
        var until = now + Life;
        var body = new PassBody(set.World, Guid.Parse(a.Community).ToString(), person.ToString(), now.ToUnixTimeSeconds(), until.ToUnixTimeSeconds(), chance.Id().ToString("N"), life, a.PlayerKey);
        lock (r) return new(Paper.Write(body, r.Kid, r.Key), person.ToString(), until);
    }

    public Task<List<(Guid Community, Guid Person)>> CardsOf(Tx t, Guid account) =>
        t.Many<(Guid, Guid)>("select community, person from pass.card where account = @account order by community", new { account });
    public async Task Tell(Tx t, Guid account, string kind, DateTimeOffset? until)
    {
        foreach (var (community, person) in await CardsOf(t, account)) await places.Tell(t, community, kind, person, until);
    }
    public Task Forget(Tx t, Guid account) => t.Do("delete from pass.card where account = @account", new { account });

    /// <summary>All valid keys are public; the newest one whose private half lies in our folder signs (PASS-9).</summary>
    public async Task LoadKeys(Tx t)
    {
        var all = (await t.Many<(string Kid, byte[] Public, DateTimeOffset? Withdrawn)>("select kid, public, withdrawn_at from pass.key order by made desc"))
            .Select(k => new PassKey(k.Kid, Paper.Text(k.Public), k.Withdrawn != null)).ToArray();
        var old = ring;
        if (old != null && old.All.SequenceEqual(all)) return;
        foreach (var k in all.Where(k => !k.Withdrawn))
            if (folder.Pem("pass-" + k.Kid + ".pem") is { } pem) { ring = new(all, k.Kid, pem); return; }
        ring = null;
    }
    public async Task<Yes> Withdraw(Tx t, string kid)
    {
        if (await t.One<string>("select kid from pass.key where kid = @kid and withdrawn_at is null for update", new { kid }) == null) return new();
        await t.Journal("withdraw", new { kid });
        await SetWithdrawn(t, kid); return new();
    }
    public Task SetWithdrawn(Tx t, string kid) => t.Do("update pass.key set withdrawn_at = @Now where kid = @kid and withdrawn_at is null", new { kid, t.Now });
}
