using System.Security.Cryptography;
using System.Text.Json;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Shell;

namespace Online.Pass;

public sealed class Passes(Places places, Signers signers, DoorSettings set)
{
    public static readonly TimeSpan Life = TimeSpan.FromHours(72);

    /// <summary>The person's number in this community: made once, random, for ever (PASS-1). The account is held, so a ban waits for us or we for it (PASS-6).</summary>
    public async Task<(Guid Person, string City)> Card(Tx t, Caller me, PassAsk a)
    {
        using (var k = Paper.PublicKey(a.PlayerKey ?? "")) if (k == null) throw new Refuse(Refusals.BadKey);
        if (!Guid.TryParse(a.Community, out var community) || await places.KeyOf(t, community) is not { } city) throw new Refuse(Refusals.NoSuchCommunity, 404);
        var key = SHA256.HashData(Paper.Bytes(a.PlayerKey!)!);
        if (await t.One<(Guid Person, byte[] Key)?>("select person, player_key from pass.card where community = @community and account = @Account", new { community, me.Account }) is { } had
            && had.Key.AsSpan().SequenceEqual(key)) return (had.Person, city);
        await OneNumber(t, community, me.Account);
        var mine = await t.One<Guid>("""
            insert into pass.card (community, account, person, player_key, made) values (@community, @Account, coalesce((select k.person from pass.kept k where k.community = @community and k.account = @Account), @person), @key, @Now)
            on conflict (community, account) do update set player_key = @key returning person
            """, new { community, me.Account, person = t.Chance.Id(), key, t.Now });
        // every key he ever showed: passes with an older one are still good for 72 hours
        await t.Do("insert into pass.player_key (hash, person) values (@key, @mine) on conflict do nothing", new { key, mine });
        return await t.One<Guid>("select person from pass.player_key where hash = @key", new { key }) == mine ? (mine, city) : throw new Refuse(Refusals.KeyUsedElsewhere, 409);
    }
    /// <summary>Signed after the commit: no row is held while we calculate.</summary>
    public PassAnswer Sign(PassAsk a, Guid person, string city, long life, DateTimeOffset now, Chance chance)
    {
        var until = now + Life;
        var body = new PassBody(set.World, Guid.Parse(a.Community).ToString(), person.ToString(), now.ToUnixTimeSeconds(), until.ToUnixTimeSeconds(), chance.Id().ToString("N"), life, a.PlayerKey);
        var (keys, pass) = signers.Both(Kinds.Pass, JsonSerializer.SerializeToUtf8Bytes(body, Json.Default.PassBody)); return new(pass, person.ToString(), until, city, keys);
    }

    /// <summary>PLAY-1: is this a pass of ours for him, and does it still count? Nothing is kept: nobody reads it yet.</summary>
    public async Task<PlayingAnswer> Playing(Tx t, Caller me, PlayingAsk a)
    {
        ECDsa? ours = null; var p = Paper.Read(a.Pass ?? "", kid => ours = signers.Open(Kinds.Pass, kid) is { } k ? Paper.PublicKey(k) : null, out var why); ours?.Dispose();
        if (p == null) throw new Refuse(why); if (p.World != set.World) throw new Refuse(Refusals.PassBad);
        if (p.Until <= t.Now.ToUnixTimeSeconds()) throw new Refuse(Refusals.PassOld);
        if (!Guid.TryParse(p.Community, out var community) || !Guid.TryParse(p.Person, out var person) || !(await Who(t, community, [person])).TryGetValue(person, out var account) || account != me.Account) throw new Refuse(Refusals.NotYours, 403);
        return new(set.NextPlaying);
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
    /// <summary>A card and a trip may both make his first number here at the same moment: one waits for the other.</summary>
    static Task OneNumber(Tx t, Guid community, Guid account) => t.Do("select pg_advisory_xact_lock(hashtextextended(@key, 7))", new { key = $"{community} {account}" });
    /// <summary>He is about to come on a trip: his number there, made now if he was never there (TRIP-13). Fresh = the journal has not heard it yet: an older copy would give him another one.</summary>
    public async Task<(Guid Person, bool Fresh)> Number(Tx t, Guid community, Guid account)
    {
        await OneNumber(t, community, account); if (await t.One<Guid?>("select person from pass.kept where community = @community and account = @account", new { community, account }) is { } kept) return (kept, false);
        var person = (await As(t, community, [account])).TryGetValue(account, out var had) ? had : t.Chance.Id();
        await t.Do("insert into pass.kept (community, account, person) values (@community, @account, @person)", new { community, account, person }); return (person, true);
    }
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
}
