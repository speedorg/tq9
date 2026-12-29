using System.Text.Json;
using Online.Contract;
using Online.Shell;

namespace Online.Till;

// ---- the lines of the journal: a refund can be worked out from them alone (TILL-8)
public sealed record Part(string Lot, long Coins);
/// <param name="PriceNo">The number of the price table; without one the order was made from a pack.</param>
public sealed record AskedEntry(string Order, Guid Account, Guid Request, string Pack, long Coins, long Cents, string? Country = null, string? Currency = null, long? PriceNo = null);
/// <param name="Back">There was no room for it any more: frozen and to be given back, in this one line. Two lines would be half of it after a crash (TILL-11).</param>
/// <param name="Tax">So much of the cents is tax, and when the shop took the money: its own words.</param>
public sealed record PaidEntry(string Order, bool? Back = null, long? Tax = null, DateTimeOffset? Charged = null);
/// <summary>Given up: its room is free for others.</summary>
public sealed record FailedEntry(string Order);
public sealed record SpentEntry(Guid Id, Guid Account, Guid Request, string Thing, long Coins, Part[] Parts);
/// <param name="Ends">The things he said yes to losing (TILL-25).</param>
/// <param name="Said">The shop's own word why money went back (TILL-17).</param>
public sealed record HoldEntry(string Order, string Hold, string? Why, long PartCents, string? By, bool Denied = false, string[]? Ends = null, string? Said = null);
/// <summary>A word of the shop that cannot be true, about money that went back.</summary>
public sealed record DoubtEntry(string Order, string Word);
public sealed record FreeEntry(string Order, bool Denied, string? By);
public sealed record BackEntry(string Order, string How, string? Why = null, long? Tax = null, DateTimeOffset? Charged = null);
public sealed record GiftEntry(string Lot, Guid Account, long Coins, string By, string Reason);
public sealed record SalesEntry(string Till, bool Open, string By);
public sealed record LetEntry(string Till, string By);

/// <summary>Who has how many coins, from which order, and what they became. Every act holds the purse of the person first.</summary>
public sealed partial class Books(TillSettings set)
{
    public sealed record Order(long Id, Guid Account, Guid Request, string Pack, long Coins, long Cents, string? Country, string? Currency, long? PriceNo, long? Tax, string State, DateTimeOffset Made, long PartCents);
    public sealed record Lot(long Id, Guid Account, bool Bought, long Size, long Free, string? Hold, string? HoldWhy, bool Denied, bool Gone, DateTimeOffset Made);
    const string OrderRow = "select id, account, request, pack, coins, cents, country, currency, price_no as priceno, tax, state, made, part_cents as partcents from till.orders";
    const string LotRow = "select id, account, bought, size, free, hold, hold_why as holdwhy, denied, gone, made from till.lot";

    static async Task Hold(Tx t, Guid account)
    {
        await t.Do("insert into till.purse (account) values (@account) on conflict do nothing", new { account });
        await t.One<Guid>("select account from till.purse where account = @account for update", new { account });
    }
    /// <summary>The order, with the purse of its owner held, and of everybody who owns something together with its coins (SHARE-5). More of them by the time we hold these? Then all are let go and held anew, in order.</summary>
    static async Task<Order?> Held(Tx t, long id)
    {
        if (await t.One<Guid?>("select account from till.orders where id = @id", new { id }) is not { } owner) return null;
        await t.Do("savepoint purses");
        for (List<Guid> who = [owner, .. await Touched(t, id, owner)]; ;)
        {
            await HoldAll(t, who); var now = await Touched(t, id, owner); if (now.All(who.Contains)) break;
            await t.Do("rollback to savepoint purses"); who = [owner, .. now];
        }
        return await t.One<Order>(OrderRow + " where id = @id", new { id });
    }
    /// <summary>His coins, those under way, and those that lie in a common purchase that is not whole.</summary>
    static Task<long> Has(Tx t, Guid account) => t.One<long>("select ((select coalesce(sum(free), 0) from till.lot where account = @account) + (select coalesce(sum(coins), 0) from till.orders where account = @account and state = 'asked') + (select coalesce(sum(coins), 0) from till.spending where account = @account and held))::bigint", new { account });
    static Task<Lot?> LotOf(Tx t, long id) => t.One<Lot>(LotRow + " where id = @id", new { id });
    static long Number(string s) => long.TryParse(s, out var n) && n > 0 ? n : throw new Refuse(Refusals.NoSuchOrder, 404);

    // ---------------------------------------------------------------- buying

    /// <summary>The order he made with this number before.</summary>
    async Task<Order?> Had(Tx t, Guid account, Guid request, Deal d)
    {
        await Hold(t, account);
        if (await t.One<Order>(OrderRow + " where account = @account and request = @request", new { account, request }) is not { } had) return null;
        return had.Pack == d.Pack && had.Cents == d.Cents && (d.Pack != "" || (had.Coins, had.Currency) == (d.Coins, d.Currency)) ? had : throw new Refuse(Refusals.BadRequest);
    }
    /// <summary>Asked before the shop is asked who he is: null = a new order, and he may buy.</summary>
    public async Task<Order?> Known(Tx t, Guid account, Guid request, Deal d)
    {
        if (await Had(t, account, request, d) is { } had) return had;
        if (!await SalesOpen(t)) throw new Refuse(Refusals.SalesShut, 503) { RetryAfter = 60 };
        return await Locked(t, account) ? throw new Refuse(Refusals.BuyingLocked, 409) : null;
    }
    /// <summary>TILL-1, 2, 16: the order is written, here and in the journal, before the shop hears of it. The same request again is the same order. It keeps its price, whatever our table says later.</summary>
    /// <param name="buyer">What the shop says of him now. Null only where the order was there already.</param>
    public async Task<Order> Buy(Tx t, Guid account, Guid request, Deal d, Buyer? buyer, long life)
    {
        if (await Known(t, account, request, d) is { } had) return had;
        if (await t.Did(request, "again", "account", account)) throw new Refuse(Refusals.BadRequest);       // nor coins
        if (buyer == null) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 1 };
        if (buyer.Locked) throw new Refuse(Refusals.BuyerLocked, 409);
        if (await Closed(t, buyer.Country)) throw new Refuse(Refusals.ClosedHere, 409);
        var (coins, no) = d.Pack != "" ? (await InPack(t, d), (long?)null) : await AtPrice(t, d, buyer);
        if (await t.One<long>("select count(*) from till.orders where account = @account and state = 'asked'", new { account }) >= 5) throw new Refuse(Refusals.TooMany);
        if (await Has(t, account) + coins > set.MostCoins) throw new Refuse(Refusals.PurseFull);
        for (var turn = 0; ; turn++)
        {
            var id = Fresh(t, life);
            if (await t.One<bool>("select exists (select from till.orders where id = @id) or exists (select from till.lot where id = @id)", new { id })) { if (turn > 9) throw new InvalidOperationException("no free order number"); continue; }
            var e = new AskedEntry(id.ToString(), account, request, d.Pack, coins, d.Cents, buyer.Country, no == null ? null : d.Currency, no);
            await t.Journal("asked", e); await SetAsked(t, e, t.Now); return (await t.One<Order>(OrderRow + " where id = @id", new { id }))!;
        }
    }
    /// <summary>The number of our life stands in the upper half: a number given in a life that was lost never comes again. Orders are even, gifts odd: the two never meet, though each is looked up in its own table.</summary>
    static long Fresh(Tx t, long life, bool gift = false) => life is >= 0 and < int.MaxValue - 1 ? life + 1 << 32 | BitConverter.ToUInt32(t.Chance.Bytes(4)) & ~1u | (gift ? 1u : 0) : throw new InvalidOperationException("the number of the life is out of range");
    static async Task SetAsked(Tx t, AskedEntry e, DateTimeOffset made)
    {
        await Hold(t, e.Account);
        await t.Do("insert into till.orders (id, account, request, pack, coins, cents, country, currency, price_no, state, made, ask_at) values (@id, @Account, @Request, @Pack, @Coins, @Cents, @Country, @Currency, @PriceNo, 'asked', @made, @at)",
            new { id = long.Parse(e.Order), e.Account, e.Request, e.Pack, e.Coins, e.Cents, e.Country, e.Currency, e.PriceNo, made, at = made.AddSeconds(5) });
    }

    // ---------------------------------------------------------------- spending

    /// <summary>TILL-6: a thing for coins, once per request, whole, found coins first, then gifts, then what he paid for; inside each the oldest lot first. So his money stays refundable longest. Whoever asks says how much it may cost at most.</summary>
    public async Task<SpendAnswer> Spend(Tx t, Guid account, Guid request, string thing, long most)
    {
        await Hold(t, account);
        if (await t.One<(Guid Id, string Sku, long Coins, DateTimeOffset? Ended, Guid? Common)?>("select id, sku, coins, ended, common from till.spending where account = @account and request = @request", new { account, request }) is { } had)
            return had.Sku == thing && had.Common == null ? new(had.Id.ToString(), had.Coins, true, had.Ended, await From(t, had.Id)) : throw new Refuse(Refusals.BadRequest);
        if (await t.Did(request, "again", "account", account)) throw new Refuse(Refusals.BadRequest);       // SHARE-3: this number has had its yes and pays nothing
        if (await t.One<long?>("select coins from till.thing where sku = @thing and for_sale", new { thing }) is not { } price) throw new Refuse(Refusals.NoSuchWare, 404);
        if (price > most) throw new Refuse(Refusals.PriceChanged, 409);
        var parts = await Pick(t, account, price);
        var e = new SpentEntry(t.Chance.Id(), account, request, thing, price, parts);
        await t.Journal("spent", e); await SetSpent(t, e, t.Now); return new(e.Id.ToString(), price, false, null, await From(t, e.Id));
    }
    /// <summary>Which of his lots pay: his own, free ones, in the order of TILL-6.</summary>
    /// <param name="before">Coins he paid for after this do not count yet (SHARE-6).</param>
    static async Task<Part[]> Pick(Tx t, Guid account, long need, DateTimeOffset? before = null)
    {
        var parts = new List<Part>(); var fresh = 0L;
        foreach (var l in await t.Many<Lot>(LotRow + " where account = @account and hold is null and free > 0 order by bought, not found, made, id", new { account }))
        {
            if (l.Bought && l.Made > before) { fresh += l.Free; continue; }
            var take = Math.Min(l.Free, need); parts.Add(new(l.Id.ToString(), take)); need -= take; if (need == 0) break;
        }
        return need == 0 ? [.. parts] : throw (fresh >= need ? new Refuse(Refusals.TooFresh, 409) : new Refuse(Refusals.NotEnough));
    }
    static Task<CoinsFrom> From(Tx t, Guid spending) => t.One<CoinsFrom>("select coalesce(sum(p.coins) filter (where l.found), 0)::bigint as found, coalesce(sum(p.coins) filter (where not l.found and not l.bought), 0)::bigint as gift, coalesce(sum(p.coins) filter (where l.bought), 0)::bigint as bought from till.part p join till.lot l on l.id = p.lot where p.spending = @spending", new { spending })!;
    /// <param name="common">It is his share of this common purchase, held until everybody has paid.</param>
    static async Task SetSpent(Tx t, SpentEntry e, DateTimeOffset made, Guid? common = null)
    {
        await Hold(t, e.Account);
        await t.Do("insert into till.spending (id, account, request, sku, coins, made, common, held) values (@Id, @Account, @Request, @Thing, @Coins, @made, @common, @held)", new { e.Id, e.Account, e.Request, e.Thing, e.Coins, made, common, held = common != null });
        foreach (var p in e.Parts)
        {
            var lot = long.Parse(p.Lot);
            if (await t.Do("update till.lot set free = free - @Coins where id = @lot and not gone", new { p.Coins, lot }) != 1) throw new InvalidOperationException($"lot {lot} is not there");
            await t.Do("insert into till.part (spending, lot, coins) values (@Id, @lot, @Coins)", new { e.Id, lot, p.Coins });
        }
    }

    // ---------------------------------------------------------------- staff

    public async Task<string> Gift(Tx t, Guid account, Guid request, long coins, string by, string reason, long life)
    {
        await Hold(t, account);
        if (await t.Did(request, "gift", "account", account))
        {
            var had = JsonSerializer.Deserialize<GiftEntry>((await t.One<string>("select body from till.journal where id = @request", new { request }))!, JournalFile.Form)!;
            return (had.Coins, had.By, had.Reason) == (coins, by, reason) ? had.Lot : throw new Refuse(Refusals.BadRequest);
        }
        if (coins is < 1 or > 1_000_000) throw new Refuse(Refusals.BadRequest);
        // first the door writes down his number, else a restore there would leave the coins with nobody
        if (!await Lasts(t, account)) throw new Refuse(Refusals.NoSuchAccount, 404);
        if (await Has(t, account) + coins > set.MostCoins) throw new Refuse(Refusals.PurseFull);
        var e = new GiftEntry((await FreshLot(t, life)).ToString(), account, coins, by, reason); await t.Journal("gift", e, request); await SetGift(t, e, t.Now); return e.Lot;
    }
    static async Task<long> FreshLot(Tx t, long life) { long id; do id = Fresh(t, life, gift: true); while (await t.One<bool>("select exists (select from till.orders where id = @id) or exists (select from till.lot where id = @id)", new { id })); return id; }
    static async Task SetGift(Tx t, GiftEntry e, DateTimeOffset made)
    {
        await Hold(t, e.Account);
        await t.Do("insert into till.lot (id, account, bought, size, free, made) values (@id, @Account, false, @Coins, @Coins, @made)", new { id = long.Parse(e.Lot), e.Account, e.Coins, made });
        await Waits(t, e.Account, "gift", e.Lot, e.Coins, [], made);
    }
    /// <summary>A person has looked at a lot that was paid back in part and lets it go on. Money that went back whole is never released: "let" books it, or a give-back for this one.</summary>
    /// <param name="back">So many cents he saw go back. More by now = look again.</param>
    /// <param name="doubts">The odd words he saw. Another one by now = look again.</param>
    public async Task Release(Tx t, long id, long back, string[] doubts, string by, Guid request)
    {
        if (await Held(t, id) is not { } o || await LotOf(t, id) is not { } l) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (await t.Did(request, "free", "order", id.ToString())) return;          // sent late once more: it frees no later hold
        if (l.Hold == "wish" || l.HoldWhy == "many-backs") throw new Refuse(Refusals.Frozen, 409);       // the shop was asked already: its answer decides
        var open = await Doubts(t, id); if (o.PartCents != back || o.State == "back" || l.Gone || !open.ToHashSet().SetEquals(doubts)) throw new Refuse(Refusals.AmountChanged, 409) { Which = [.. open] };
        var e = new FreeEntry(id.ToString(), false, by); await t.Journal("free", e, request); await SetFree(t, e);
    }
    /// <summary>Staff shut the sales, or open them (then the next check decides, also when the shop's report has a hole). In the journal: a restore must not open what a person shut.</summary>
    public static async Task Sales(Tx t, bool open, string by, Guid request)
    {
        await t.Do("select one from till.sales for update"); if (await t.Did(request, "sales", "till", "till")) return;
        var e = new SalesEntry("till", open, by); await t.Journal("sales", e, request); await SetSales(t, e);
    }
    static Task SetSales(Tx t, SalesEntry e) => t.Do("update till.sales set until = null, checked = null, why = case when @Open then 'opened' else 'staff' end, heard = case when @Open and holed then coalesce(heard, @Now) else heard end", new { e.Open, t.Now });
    /// <summary>For one hour more paybacks go through than usual, and those that waited are looked at again.</summary>
    public static async Task Let(Tx t, string by, Guid request)
    {
        await t.Do("select one from till.sales for update"); if (await t.Did(request, "let", "till", "till")) return;         // sent late once more: no second hour
        await t.Journal("let", new LetEntry("till", by), request);
        await t.Do("update till.sales set let_until = @until", new { until = t.Now.AddHours(1) });
        await t.Do("update till.orders set ask_at = @Now, asks = 0 where id in (select id from till.lot where hold_why = 'many-backs')", new { t.Now });
    }
}
