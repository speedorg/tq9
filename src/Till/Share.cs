using Online.Contract;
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

// Several people pay one thing together (SHARE). open -> whole or void, whole -> ended, and no way back.
// What somebody pays towards it is a spending of his own, held as long as not everybody has paid: so all that is true of things is true of it.
// Who takes part never changes. Whoever opens, completes or ends one holds the purses of all of them, in the order of their numbers, before anything else.
// For his own coins in an open one his own purse is enough: it cannot become whole without it (models/share.qnt).
public sealed partial class Books
{
    static readonly TimeSpan ShareLife = TimeSpan.FromDays(7), Fresh72 = TimeSpan.FromHours(72);
    const int MostTogether = 8, MostOpen = 5, SharesAtOnce = 100;
    sealed record CommonRow(Guid Id, Guid Opener, string Sku, long Coins, Guid Place, string State, DateTimeOffset Until);
    static Task<CommonRow?> Common(Tx t, Guid id) => t.One<CommonRow>("select id, opener, sku, coins, place, state, until from till.common where id = @id", new { id });
    static Task<List<Guid>> Together(Tx t, Guid common) => t.Many<Guid>("select account from till.common_who where common = @common", new { common });
    static async Task HoldAll(Tx t, IEnumerable<Guid> accounts) { foreach (var a in accounts.Distinct().Order()) await Hold(t, a); }
    /// <summary>The common purchase, with the purses of all who take part held. Whoever is not named learns nothing, not even that there is one.</summary>
    static async Task<CommonRow> HeldCommon(Tx t, Guid id, Guid account)
    {
        var who = await Together(t, id); if (!who.Contains(account)) throw new Refuse(Refusals.NotInvited, 403);
        await HoldAll(t, who); return (await Common(t, id))!;
    }

    /// <summary>He has asked this already, or null. Before the shop is asked where he lives: a known request needs nobody.</summary>
    public static async Task<ShareRow?> HadOpened(Tx t, Guid account, Guid request, string thing, Guid place, Guid[] others)
    {
        await Hold(t, account);
        if (await t.One<Guid?>("select id from till.common where opener = @account and request = @request", new { account, request }) is not { } id)
            return await t.One<bool>("select exists (select from till.spending where account = @account and request = @request)", new { account, request }) || await t.Did(request, "again", "account", account) ? throw new Refuse(Refusals.BadRequest) : null;
        var c = (await Common(t, id))!; var who = await t.Many<Guid>("select account from till.common_who where common = @id order by no", new { id });
        return c.Sku == thing && c.Place == place && who.SequenceEqual([account, .. others]) ? await Row(t, id, account) : throw new Refuse(Refusals.BadRequest);
    }
    /// <summary>SHARE-1, 2, 7: who takes part and what each pays is fixed here, and his own share goes in at once.</summary>
    /// <param name="buyer">What the shop said about him just now: the law of his country counts (TILL-24).</param>
    public async Task<ShareRow> Open(Tx t, Guid account, Guid request, string thing, long most, Guid place, Guid[] others, Buyer? buyer)
    {
        Guid[] who = [account, .. others]; if (who.Length is < 2 or > MostTogether || who.Distinct().Count() != who.Length) throw new Refuse(Refusals.BadRequest);
        await HoldAll(t, who); if (await HadOpened(t, account, request, thing, place, others) is { } had) return had;
        if (buyer == null) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 1 };
        if (await Closed(t, buyer.Country, "share")) throw new Refuse(Refusals.ClosedHere, 409);
        if (await t.One<long?>("select coins from till.thing where sku = @thing and for_sale and shown", new { thing }) is not { } price) throw new Refuse(Refusals.NoSuchWare, 404);
        if (price > most) throw new Refuse(Refusals.PriceChanged, 409); if (price < who.Length) throw new Refuse(Refusals.AmountNotAllowed);
        if (await t.One<long>("select count(*) from till.common where opener = @account and state = 'open'", new { account }) >= MostOpen) throw new Refuse(Refusals.TooMany);
        // even: at most one coin between two of them, and the first ones pay it
        ShareOf[] shares = [.. who.Select((w, i) => new ShareOf(w, price / who.Length + (i < price % who.Length ? 1 : 0)))];
        var e = new CommonEntry(t.Chance.Id(), account, request, thing, price, place, shares, t.Chance.Id(), await Pick(t, account, shares[0].Coins, t.Now - Fresh72));
        await t.Journal("common", e); await SetCommon(t, e, t.Now); return await Row(t, e.Id, account);
    }
    static async Task SetCommon(Tx t, CommonEntry e, DateTimeOffset made)
    {
        await HoldAll(t, e.Who.Select(w => w.Account));
        await t.Do("insert into till.common (id, opener, request, sku, coins, place, made, until) values (@Id, @Opener, @Request, @Thing, @Coins, @Place, @made, @until)", new { e.Id, e.Opener, e.Request, e.Thing, e.Coins, e.Place, made, until = made + ShareLife });
        for (var no = 0; no < e.Who.Length; no++) await t.Do("insert into till.common_who (common, account, no, coins) values (@Id, @Account, @no, @Coins)", new { e.Id, e.Who[no].Account, no, e.Who[no].Coins });
        await SetSpent(t, new(e.Share, e.Opener, e.Request, e.Thing, e.Who[0].Coins, e.Parts), made, e.Id);
    }

    /// <summary>He has paid already, or null.</summary>
    public static async Task<ShareRow?> HadJoined(Tx t, Guid account, Guid request, Guid id)
    {
        await Hold(t, account);
        if (await t.One<(Guid? Common, int)?>("select common, 1 from till.spending where account = @account and request = @request", new { account, request }) is { } had) return had.Common == id ? await Row(t, id, account) : throw new Refuse(Refusals.BadRequest);
        if (!(await Together(t, id)).Contains(account)) throw new Refuse(Refusals.NotInvited, 403);
        if (await t.Did(request, "again", "account", account) && await t.Did(request, "again", "common", id)) return await Row(t, id, account);
        return await Pays(t, id, account) ? await Row(t, id, account) : null;
    }
    static Task<bool> Pays(Tx t, Guid common, Guid account) => t.One<bool>("select exists (select from till.spending where account = @account and common = @common and ended is null)", new { account, common });
    /// <summary>SHARE-1, 2, 6: his share, from his own coins. With the last one the thing belongs to all of them.</summary>
    /// <param name="most">The share he saw.</param>
    public async Task<ShareRow> Join(Tx t, Guid account, Guid request, Guid id, long most, Buyer? buyer)
    {
        var c = await HeldCommon(t, id, account); if (await HadJoined(t, account, request, id) is { } had)
        {
            if (!await t.One<bool>("select exists (select from till.spending where account = @account and request = @request)", new { account, request }) && !await t.Did(request, "again", "account", account)) await t.Journal("again", new AgainEntry(account, id), request);
            return had;
        }
        if (c.State != "open" || c.Until <= t.Now) throw new Refuse(Refusals.ShareOver, 409);
        if (buyer == null) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 1 };
        if (await Closed(t, buyer.Country, "share")) throw new Refuse(Refusals.ClosedHere, 409);
        if (!await t.One<bool>("select exists (select from till.thing where sku = @Sku and for_sale and shown)", new { c.Sku })) throw new Refuse(Refusals.NoSuchWare, 404);
        var coins = await t.One<long>("select coins from till.common_who where common = @id and account = @account", new { id, account }); if (coins > most) throw new Refuse(Refusals.PriceChanged, 409);
        var e = new JoinedEntry(t.Chance.Id(), id, account, request, await Pick(t, account, coins, t.Now - Fresh72)); await t.Journal("joined", e); await SetJoined(t, e, t.Now); return await Row(t, id, account);
    }
    static async Task SetJoined(Tx t, JoinedEntry e, DateTimeOffset at)
    {
        await HoldAll(t, await Together(t, e.Common)); var c = (await Common(t, e.Common))!;
        await SetSpent(t, new(e.Id, e.Account, e.Request, c.Sku, e.Parts.Sum(p => p.Coins), e.Parts), at, e.Common);
        if (await t.Do("update till.common set state = 'whole', over = @at where id = @Common and state = 'open' and (select count(*) from till.spending where common = @Common and ended is null) = (select count(*) from till.common_who where common = @Common)", new { e.Common, at }) == 1)
            await t.Do("update till.spending set held = false, made = @at where common = @Common and ended is null", new { e.Common, at });
    }

    // ---------------------------------------------------------------- his coins back

    /// <summary>SHARE-3: as long as it is not whole he takes his share out again.</summary>
    public static async Task<ShareRow> Leave(Tx t, Guid account, Guid share)
    {
        await Hold(t, account);
        if (await t.One<(Guid? Common, bool Held, bool Ended)?>("select common, held, ended is not null from till.spending where id = @share and account = @account", new { share, account }) is not ({ } common, var held, var ended)) throw new Refuse(Refusals.NotInvited, 403);
        if (!ended && !held) throw new Refuse(Refusals.ShareOver, 409);
        if (!ended) { var e = new LeftEntry(share, account); await t.Journal("left", e); await SetLeft(t, e, t.Now); }
        return await Row(t, common, account);
    }
    static async Task SetLeft(Tx t, LeftEntry e, DateTimeOffset at) { await Hold(t, e.Account); await Out(t, await t.Many<Guid>("select id from till.spending where id = @Id and held", new { e.Id }), at); }
    /// <summary>Whoever opened it ends it for all, as long as it is not whole.</summary>
    public static async Task<ShareRow> Close(Tx t, Guid account, Guid id)
    {
        var c = await HeldCommon(t, id, account); if (c.Opener != account) throw new Refuse(Refusals.NotYours, 403);
        if (c.State is "whole" or "ended") throw new Refuse(Refusals.ShareOver, 409);
        if (c.State == "open") { var e = new VoidEntry(id, "closed"); await t.Journal("void", e); await SetVoid(t, e, t.Now); }
        return await Row(t, id, account);
    }
    /// <summary>SHARE-3: seven days are over. Both copies may come to it: whoever holds the purses first does it, the other one finds nothing to do.</summary>
    public static async Task TimeUp(Tx t, Guid id)
    {
        await HoldAll(t, await Together(t, id)); if (await Common(t, id) is not { State: "open" } c || c.Until > t.Now) return;
        var e = new VoidEntry(id, "time"); await t.Journal("void", e); await SetVoid(t, e, t.Now);
    }
    public static Task<List<Guid>> TimesUp(Tx t) => t.Many<Guid>("select id from till.common where state = 'open' and until <= @Now order by until limit 50", new { t.Now });
    static async Task SetVoid(Tx t, VoidEntry e, DateTimeOffset at)
    {
        await HoldAll(t, await Together(t, e.Common)); if (await t.Do("update till.common set state = 'void', why = @Why, over = @at where id = @Common and state = 'open'", new { e.Common, e.Why, at }) != 1) return;
        var opener = (await Common(t, e.Common))!.Opener; var live = await t.Many<(Guid Id, Guid Account, long Coins)>("select id, account, coins from till.spending where common = @Common and held order by account", new { e.Common });
        await Out(t, [.. live.Select(x => x.Id)], at); foreach (var x in live) if (e.Why != "closed" || x.Account != opener) await Waits(t, x.Account, "share", x.Id.ToString(), x.Coins, [], at);
    }
    /// <summary>Every coin back to the lot it came from. Whatever is no longer held stays as it is.</summary>
    static async Task Out(Tx t, List<Guid> shares, DateTimeOffset at)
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
        await Out(t, [.. live.Select(x => x.Id)], at); if (!his) foreach (var x in live) await Waits(t, x.Account, "share", x.Id.ToString(), x.Coins, [], at);
    }
    /// <summary>SHARE-4: the money of one of them went back, so it is over for all. The others get the coins of their own share, and are told. His own part ends with his lot.</summary>
    /// <returns>Who else lost something.</returns>
    static async Task<List<Guid>> EndFor(Tx t, Guid[] hit, DateTimeOffset at)
    {
        var commons = (await t.Many<Guid>("select common from till.spending where id = any(@hit) and common is not null and not held", new { hit })).ToArray(); if (commons.Length == 0) return [];
        var others = await t.Many<(Guid Id, Guid Account, string Sku, long Coins)>("select id, account, sku, coins from till.spending where common = any(@commons) and ended is null and id <> all(@hit) order by account, id", new { commons, hit });
        await t.Do("update till.common set state = 'ended', why = 'back', over = @at where id = any(@commons)", new { commons, at }); await Out(t, [.. others.Select(x => x.Id)], at);
        foreach (var x in others) await Waits(t, x.Account, "share", x.Id.ToString(), x.Coins, [x.Sku], at);
        return [.. others.Select(x => x.Account).Distinct()];
    }
    /// <summary>SHARE-5: whose purses change if the money of this order goes back: his, and those of everybody who owns something together with this lot.</summary>
    static Task<List<Guid>> Touched(Tx t, long lot) => t.Many<Guid>("select distinct w.account from till.part p join till.spending s on s.id = p.spending join till.common_who w on w.common = s.common where p.lot = @lot and s.ended is null and not s.held", new { lot });

    /// <summary>OUT-3: the journal was lost while his purchases were open. One of them may have become whole after the backup, and the cities of the others may still show what nobody pays any more. Also when it was closed since, or is known to be over: to look once more costs nothing.</summary>
    static Task<List<Guid>> MaybeWhole(Tx t, Guid account) => t.Many<Guid>("select distinct w.account from till.out o join till.common c on c.made <= o.lost join till.common_who me on me.common = c.id and me.account = @account join till.common_who w on w.common = c.id and w.account <> @account", new { account });

    // ---------------------------------------------------------------- what he sees

    /// <summary>SHARE-7: the others by the number of their account: the door makes of it the one under which this community knows them. Nothing about where the coins of somebody come from.</summary>
    static async Task<ShareRow[]> Rows(Tx t, Guid account, string which, object with) =>
        [.. (await t.Many<(Guid Id, Guid Place, string Sku, long Coins, string State, DateTimeOffset Until, bool Mine, Guid Who, long Pays, Guid? Share)>($"""
            select c.id, c.place, c.sku, c.coins, c.state, c.until, c.opener = @account, w.account, w.coins, s.id
            from (select c.*, c.opener = @account or exists (select from till.spending p where p.common = c.id and p.account = @account and p.ended is null) as his from till.common c join till.common_who me on me.common = c.id and me.account = @account where {which}) c
            join till.common_who w on w.common = c.id left join till.spending s on s.common = c.id and s.account = w.account and s.ended is null order by (c.state = 'open') desc, c.his desc, c.made desc, c.id, w.no
            """, with)).GroupBy(x => x.Id).Select(g => (g.First(), g.ToArray())).Select(x => new ShareRow(x.Item1.Id.ToString(), x.Item1.Place.ToString(), x.Item1.Sku, x.Item1.Coins, x.Item1.State, x.Item1.Until, x.Item1.Mine,
                x.Item2.FirstOrDefault(w => w.Who == account).Share?.ToString(), [.. x.Item2.Select(w => new ShareWho(w.Who.ToString(), w.Pays, w.Share != null, w.Who == account))]))];
    static async Task<ShareRow> Row(Tx t, Guid id, Guid account) => (await Rows(t, account, "c.id = @id", new { id, account })).Single();
    /// <summary>The open ones first, and among them those he opened or pays for: invitations of others never push out the one his coins lie in.</summary>
    static Task<ShareRow[]> SharesOf(Tx t, Guid account) => Rows(t, account, "c.state in ('open', 'whole') order by (c.state = 'open') desc, his desc, c.made desc, c.id limit @SharesAtOnce", new { account, SharesAtOnce });
}
