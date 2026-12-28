using Online.Contract;
using Online.Door;
using Online.Shell;

namespace Online.Communities;

public sealed record BulkEntry(Guid Id, string Kind, string What, string Text, string By, DateTimeOffset Made);
public sealed record PlaceEntry(Guid Id, Guid Community, DateTimeOffset Until, string By);

/// <summary>Orders that are about no person: for all communities at once, and those need a second key that is not on this machine (BULK-1); or the place of one community in our list.</summary>
public sealed class Bulk(Places places, Signers signers, DoorSettings set)
{
    public static readonly DateTimeOffset ForGood = DateTimeOffset.FromUnixTimeSeconds(253402300799);
    static readonly TimeSpan MostAhead = TimeSpan.FromDays(30);

    /// <summary>A community that registers now is either told here or finds the order when it is made: never neither.</summary>
    public async Task<Yes> Send(Tx t, BulkAsk a)
    {
        if (!Guid.TryParse(a.Request, out var id) || a.By is not { Length: > 0 and <= 40 } || a.Text is not { Length: <= Paper.MaxLength }) throw new Refuse(Refusals.BadRequest);
        if (await t.Did(id, "bulk", "text", a.Text)) return new();
        // the same words that the city will read; here only so that a mistake is seen before it is everywhere
        var b = Signed.Open(a.Text, Kinds.Bulk, Json.Default.BulkBody, set.World, null, kid => signers.Open(Kinds.Bulk, kid), out var why) ?? throw new Refuse(why);
        if (!b.Fits()) throw new Refuse(Refusals.BrokenText);
        if (b.From > (t.Now + MostAhead).ToUnixTimeSeconds()) throw new Refuse(Refusals.BadRequest);
        var e = new BulkEntry(id, b.Kind, b.What, a.Text, a.By, t.Now); await t.Journal("bulk", e, id); await Set(t, e); return new();
    }
    public async Task Set(Tx t, BulkEntry e)
    {
        await t.Do("select pg_advisory_xact_lock(8)");
        await t.Do("insert into communities.bulk (id, kind, what, text, made) values (@Id, @Kind, @What, @Text, @Made) on conflict do nothing", e);
        await places.TellAll(t, e.Id);
    }

    /// <summary>A community is not shown in our list until then. Its players still come in with our pass, and it hears of it.</summary>
    public async Task<Yes> Place(Tx t, PlaceAsk a)
    {
        if (!Guid.TryParse(a.Request, out var id) || !Guid.TryParse(a.Community, out var community) || a.By is not { Length: > 0 and <= 40 } || a.Back && a.Until != null || a.Until <= t.Now) throw new Refuse(Refusals.BadRequest);
        if (await t.Did(id, "place", "community", community)) return new();
        if (!await places.Alone(t, community)) throw new Refuse(Refusals.NoSuchCommunity, 404);
        var e = new PlaceEntry(id, community, a.Back ? t.Now : a.Until is { } u && u < ForGood ? u : ForGood, a.By); await t.Journal("place", e, id); await Set(t, e); return new();
    }
    public Task Set(Tx t, PlaceEntry e) => places.Hide(t, e.Community, e.Until, e.Until == ForGood ? null : e.Until);
}
