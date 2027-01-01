using Online.Shell;

namespace Online.Till;

public sealed record ShareOf(Guid Account, long Coins);
/// <summary>A common purchase begins, and the share of him who opens it lies in it: one line, so that there is none without a coin (SHARE-1).</summary>
public sealed record CommonEntry(Guid Id, Guid Opener, Guid Request, string Thing, long Coins, Guid Place, ShareOf[] Who, Guid Share, Part[] Parts);
/// <summary>That it is whole with the last one stands in no line: it follows from who has paid.</summary>
public sealed record JoinedEntry(Guid Id, Guid Common, Guid Account, Guid Request, Part[] Parts);
/// <summary>He asked with a new number for what he had paid already, and heard yes. That number never takes a coin, also when he takes his share out later (SHARE-3).</summary>
public sealed record AgainEntry(Guid Account, Guid Common);
public sealed record LeftEntry(Guid Id, Guid Account);
/// <param name="Why">closed or time</param>
public sealed record VoidEntry(Guid Common, string Why);

// Several people pay one thing together (SHARE): what each act does to the books. open -> whole or void, whole -> ended, and no way back.
// What somebody pays towards it is a spending of his own, held as long as not everybody has paid: so all that is true of things is true of it.
// Who takes part never changes. Whoever opens, completes or ends one holds the purses of all of them, in the order of their numbers, before anything else.
// For his own coins in an open one his own purse is enough: it cannot become whole without it.
public sealed partial class Books
{
    static readonly TimeSpan ShareLife = TimeSpan.FromDays(7);
    sealed record CommonRow(Guid Id, Guid Opener, string Sku, long Coins, Guid Place, string State, DateTimeOffset Until);
    static Task<CommonRow?> Common(Tx t, Guid id) => t.One<CommonRow>("select id, opener, sku, coins, place, state, until from till.common where id = @id", new { id });
    static Task<List<Guid>> Together(Tx t, Guid common) => t.Many<Guid>("select account from till.common_who where common = @common", new { common });
    static async Task HoldAll(Tx t, IEnumerable<Guid> accounts) { foreach (var a in accounts.Distinct().Order()) await Hold(t, a); }
    static Task<bool> Pays(Tx t, Guid common, Guid account) => t.One<bool>("select exists (select from till.spending where account = @account and common = @common and ended is null)", new { account, common });

    static async Task SetCommon(Tx t, CommonEntry e, DateTimeOffset made)
    {
        await HoldAll(t, e.Who.Select(w => w.Account));
        await t.Do("insert into till.common (id, opener, request, sku, coins, place, made, until) values (@Id, @Opener, @Request, @Thing, @Coins, @Place, @made, @until)", new { e.Id, e.Opener, e.Request, e.Thing, e.Coins, e.Place, made, until = made + ShareLife });
        for (var no = 0; no < e.Who.Length; no++) await t.Do("insert into till.common_who (common, account, no, coins) values (@Id, @Account, @no, @Coins)", new { e.Id, e.Who[no].Account, no, e.Who[no].Coins });
        await SetSpent(t, new(e.Share, e.Opener, e.Request, e.Thing, e.Who[0].Coins, e.Parts), made, e.Id);
    }
    static async Task SetJoined(Tx t, JoinedEntry e, DateTimeOffset at)
    {
        await HoldAll(t, await Together(t, e.Common)); var c = (await Common(t, e.Common))!;
        await SetSpent(t, new(e.Id, e.Account, e.Request, c.Sku, e.Parts.Sum(p => p.Coins), e.Parts), at, e.Common);
        if (await t.Do("update till.common set state = 'whole', over = @at where id = @Common and state = 'open' and (select count(*) from till.spending where common = @Common and ended is null) = (select count(*) from till.common_who where common = @Common)", new { e.Common, at }) == 1)
            await t.Do("update till.spending set held = false, made = @at where common = @Common and ended is null", new { e.Common, at });
    }
    static Task SetAgain(Tx t, AgainEntry e) => t.Do("update till.common_who set again = again + 1 where common = @Common and account = @Account", e);
    static async Task SetLeft(Tx t, LeftEntry e, DateTimeOffset at) { await Hold(t, e.Account); await PutBack(t, await t.Many<Guid>("select id from till.spending where id = @Id and held", new { e.Id }), at); }
    static async Task SetVoid(Tx t, VoidEntry e, DateTimeOffset at)
    {
        await HoldAll(t, await Together(t, e.Common)); if (await t.Do("update till.common set state = 'void', why = @Why, over = @at where id = @Common and state = 'open'", new { e.Common, e.Why, at }) != 1) return;
        var opener = (await Common(t, e.Common))!.Opener; var live = await t.Many<(Guid Id, Guid Account, long Coins)>("select id, account, coins from till.spending where common = @Common and held and ended is null order by account", new { e.Common });
        await PutBack(t, [.. live.Select(x => x.Id)], at); foreach (var x in live) if (e.Why != "closed" || x.Account != opener) await Waits(t, x.Account, "share", x.Id.ToString(), x.Coins, [], at);
    }
    /// <summary>Every coin back to the lot it came from. Whatever is no longer held stays as it is.</summary>
    static async Task PutBack(Tx t, List<Guid> shares, DateTimeOffset at)
    {
        if (shares.Count == 0) return; var ids = shares.ToArray();
        await t.Do("update till.lot l set free = l.free + x.coins from (select lot, sum(coins)::bigint as coins from till.part where spending = any(@ids) group by lot) x where l.id = x.lot and not l.gone", new { ids });
        await t.Do("update till.spending set ended = @at, held = false where id = any(@ids)", new { ids, at });
    }
    /// <summary>SHARE-4: a lot that waits for the shop or for a person pays for nothing that is not whole: what lay in an open one comes out in the same act.</summary>
    /// <param name="his">He wished it himself, so it is no news to him.</param>
    static async Task OutOfOpen(Tx t, long lot, DateTimeOffset at, bool his)
    {
        var live = await t.Many<(Guid Id, Guid Account, long Coins)>("select s.id, s.account, s.coins from till.spending s join till.part p on p.spending = s.id where p.lot = @lot and s.held order by s.id", new { lot });
        await PutBack(t, [.. live.Select(x => x.Id)], at); if (!his) foreach (var x in live) await Waits(t, x.Account, "share", x.Id.ToString(), x.Coins, [], at);
    }
    /// <summary>SHARE-4: the money of one of them went back, so it is over for all. The others get the coins of their own share, and are told. His own part ends with his lot.</summary>
    /// <returns>Who else lost something.</returns>
    static async Task<List<Guid>> EndFor(Tx t, Guid[] hit, DateTimeOffset at)
    {
        var commons = (await t.Many<Guid>("select common from till.spending where id = any(@hit) and common is not null and not held", new { hit })).ToArray(); if (commons.Length == 0) return [];
        var others = await t.Many<(Guid Id, Guid Account, string Sku, long Coins)>("select id, account, sku, coins from till.spending where common = any(@commons) and ended is null and id <> all(@hit) order by account, id", new { commons, hit });
        await t.Do("update till.common set state = 'ended', why = 'back', over = @at where id = any(@commons)", new { commons, at }); await PutBack(t, [.. others.Select(x => x.Id)], at);
        foreach (var x in others) await Waits(t, x.Account, "share", x.Id.ToString(), x.Coins, [x.Sku], at);
        return [.. others.Select(x => x.Account).Distinct()];
    }
    /// <summary>SHARE-5: whose purses change if the money of this order goes back: his, and those of everybody who owns something together with this lot, or may since a loss (OUT-3).</summary>
    static async Task<List<Guid>> Touched(Tx t, long lot, Guid owner) => [.. await t.Many<Guid>("select distinct w.account from till.part p join till.spending s on s.id = p.spending join till.common_who w on w.common = s.common where p.lot = @lot and s.ended is null and not s.held", new { lot }), .. await MaybeWorn(t, lot) ? await MaybeWhole(t, owner) : []];
    /// <summary>OUT-3: the journal was lost while his purchases were open. One of them may have become whole after the backup, and the cities of the others may still show what nobody pays any more. Also when it was closed since, or is known to be over: to look once more costs nothing.</summary>
    static Task<List<Guid>> MaybeWhole(Tx t, Guid account) => t.Many<Guid>("select distinct w.account from till.out o join till.common c on c.made <= o.lost join till.common_who me on me.common = c.id and me.account = @account join till.common_who w on w.common = c.id and w.account <> @account", new { account });
}
