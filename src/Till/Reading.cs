using Online.Contract;
using Online.Shell;

namespace Online.Till;


// Looking at the books, and playing the journal again (TILL-8, 9)
public sealed partial class Books
{
    // ---------------------------------------------------------------- reading and checking

    public static async Task<string> StateOf(Tx t, long id, Guid account) =>
        await t.One<string>("select state from till.orders where id = @id and account = @account", new { id, account }) ?? throw new Refuse(Refusals.NoSuchOrder, 404);
    /// <summary>TILL-25: how it stands, and once the money went back the receipt, the same one whenever he asks.</summary>
    public static async Task<OrderAnswer> Answer(Tx t, long id, Guid account) => new(id.ToString(), await StateOf(t, id, account), (await Receipts(t, account)).GetValueOrDefault(id));
    static async Task<Dictionary<long, Receipt>> Receipts(Tx t, Guid account) =>
        (await t.Many<(long Id, DateTimeOffset At, long Cents, string Currency)>("select id, back_at, cents, currency from till.orders where account = @account and state = 'back'", new { account })).ToDictionary(r => r.Id, r => new Receipt(r.Id.ToString(), r.At, r.Cents, r.Currency));
    public static Task<bool> SalesOpen(Tx t) => t.One<bool>("select coalesce(until > @Now, false) from till.sales", new { t.Now });
    public static async Task<TillAnswer> State(Tx t)
    {
        var (until, why) = await t.One<(DateTimeOffset?, string?)>("select until, why from till.sales");
        var held = await t.Many<(long Id, Guid Account, string Hold, string? Why, long Size, long Cents, long Back, int Asks, string Currency)>("select l.id, l.account, l.hold, l.hold_why, l.size, o.cents, o.part_cents, o.asks, o.currency from till.lot l join till.orders o on o.id = l.id where l.hold is not null order by l.made limit 200");
        var odd = (await t.Many<(long Id, string Word)>("select order_id, word from till.doubt where not judged and order_id = any(@ids)", new { ids = held.Select(l => l.Id).ToArray() })).ToLookup(x => x.Id, x => x.Word);
        return new(until, why, await t.One<long>("select count(*) from till.orders where ask_at is not null"), [.. held.Select(l => new HeldLot(l.Id.ToString(), l.Account.ToString(), l.Hold, l.Why, l.Size, l.Cents, l.Back, l.Asks, [.. odd[l.Id]], l.Currency))],
            [.. (await t.Many<(string No, string Said, DateTimeOffset At)>("select order_no, said, at from till.strange order by at desc limit 200")).Select(x => new StrangeWord(x.No, x.Said, x.At))],
            await t.One<DateTimeOffset?>("select min(at) from till.change where n > (select fetched from till.out) and at < @before", new { before = t.Now.AddMinutes(-10) }),
            [.. (await t.Many<(long Id, Guid Account, string? Why, bool Locks, DateTimeOffset? At)>("""
                select o.id, o.account, coalesce(l.why, o.back_why), l.why is not null, coalesce(l.at, o.back_at) from till.orders o left join till.locked l on l.order_id = o.id and not l.judged
                where l.why is not null or o.state = 'back' order by l.why is null, coalesce(l.at, o.back_at) desc limit 200
                """)).Select(b => new BackRow(b.Id.ToString(), b.Account.ToString(), b.Why, b.Locks, b.At))],
            [.. await t.Many<string>("select distinct s.sku from till.spending s where s.ended is null and not exists (select from till.thing g where g.sku = s.sku) order by s.sku limit 200")],
            await t.One<long?>(TableInForce), [.. (await t.Many<(string What, string Name, string By, string Reason, DateTimeOffset At)>("select what, name, by_whom, reason, at from till.shut where shut order by what, name")).Select(x => new ShutRow(x.What, x.Name, x.By, x.Reason, x.At))]);
    }
    /// <summary>OUT-2, 3: what was taken back after this number; never past one whose journal line is not written. That he asks from here on says that he has told what came before.</summary>
    public static async Task<OutAnswer> Out(Tx t, long after)
    {
        await t.Do("update till.out set fetched = @after where fetched <> @after", new { after });
        return new([.. (await t.Many<(long N, Guid Account, long Looks)>("""
            select n, account, looks from till.change where n > @after
              and n < coalesce((select min(w.n) from till.change w join till.journal j on j.id = w.entry where not j.written), 9223372036854775807)
            order by n limit 500
            """, new { after })).Select(c => new OutRow(c.N, c.Account.ToString(), c.Looks))]);
    }

    public async Task<PurseAnswer> Purse(Tx t, Guid account)
    {
        // the orders first: one that is paid in between then stands there as under way, never as nothing
        var orders = await t.Many<Order>(OrderRow + " where account = @account and (state <> 'failed' or made > @from) order by made desc, id", new { account, from = t.Now.AddDays(-30) }); 
        // what lies in open common purchases comes with the lots, as one more line without a number: in one look, so that no coin is seen twice or not at all
        var lots = await t.Many<Lot>(LotRow + " where account = @account and not gone union all select 0, @account, false, sum(coins)::bigint, sum(coins)::bigint, 'share', null, false, false, min(made) from till.spending where account = @account and held having count(*) > 0 order by made, id", new { account });
        // what hangs on each before the things: one that is bought in between then stands in no list, and his yes leads to "look again"; never a list with a thing he was not shown
        var hangs = (await t.Many<(long Lot, string Id)>("select p.lot, s.id::text from till.spending s join till.part p on p.spending = s.id join till.lot l on l.id = p.lot where s.account = @account and s.ended is null and l.bought order by s.made, s.id", new { account })).ToLookup(x => x.Lot, x => x.Id);
        // OUT-6: the things and the number of his looks in one look at the books; without things one row that has only the number
        var things = await t.Many<(long Looks, Guid? Id, string? Sku, long? Coins, DateTimeOffset? Made)>("select l.looks, s.id, s.sku, s.coins, s.made from (select " + LooksNumber + " as looks) l left join till.spending s on s.account = @account and s.ended is null and not s.held order by s.made desc, s.id", new { account });
        var receipts = await Receipts(t, account); DateTimeOffset? Until(Order o) => lots.FirstOrDefault(l => l.Id == o.Id) is { Hold: null, Denied: false } && o.Made >= t.Now.AddDays(-set.WishDays) ? o.Made.AddDays(set.WishDays) : null;       // the same rule as in Wish
        var waits = await t.Many<WaitLine>("select why, lot, coins, ended, at from till.waits where account = @account order by n limit @WaitsAtOnce", new { account, WaitsAtOnce });
        var more = waits.Count < WaitsAtOnce ? 0 : await t.One<long>("select count(*) from till.waits where account = @account", new { account }) - waits.Count; more = Math.Max(0, more);        // he may have seen some meanwhile
        return new(lots.Where(l => l.Hold == null).Sum(l => l.Free), lots.Where(l => l.Hold is not (null or "share")).Sum(l => l.Free), [.. things.Where(x => x.Id != null).Select(x => new PurseThing(x.Id.ToString()!, x.Sku!, x.Coins!.Value, x.Made!.Value))],
            [.. orders.Select(o => new PurseOrder(o.Id.ToString(), o.Coins, o.Cents, o.Currency, o.State, lots.FirstOrDefault(l => l.Id == o.Id)?.Hold, o.Made, Until(o), [.. hangs[o.Id]], receipts.GetValueOrDefault(o.Id)))], things[0].Looks, [.. waits.Select(w => new WaitRow($"{w.Why}:{w.Lot}", w.Why, w.Coins, w.Ended, w.At))], more, lots.Where(l => l.Hold == "share").Sum(l => l.Free), await SharesOf(t, account));
    }
    sealed class WaitLine { public string Why { get; init; } = ""; public string Lot { get; init; } = ""; public long Coins { get; init; } public string[] Ended { get; init; } = []; public DateTimeOffset At { get; init; } }
    /// <param name="buyer">Null = the shop did not say who he is.</param>
    public async Task<WaresAnswer> Wares(Tx t, Buyer? buyer)
    {
        var (p, no) = buyer == null ? (null, Refusals.ShopAway) : await PriceFor(t, buyer);
        return new(p == null ? null : new(buyer!.Currency, p.Coins, p.Amount, (set.LeastOrder + p.Coins - 1) / p.Coins * p.Coins, set.MostOrder / p.Coins * p.Coins), [.. await t.Many<Thing>("select sku, coins, for_sale as forsale from till.thing where shown order by sku")], no);
    }
    /// <summary>TILL-19: what the shop took in this month, by its own clock, for each country and currency: worked out from our orders, and beside it from the lines of its report. Money that went back stands in the month in which it was taken. Different currencies are never added.</summary>
    public static async Task<SumsAnswer> Sums(Tx t, string? month)
    {
        if (month?.Length != 7 || !DateTimeOffset.TryParseExact(month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var from) || from.Year is < 2000 or > 9000) throw new Refuse(Refusals.BadRequest);
        // a wrong number of the shop may be as large as numbers go: the sum then stops at the largest, and the difference is seen all the same
        static string Sum(string of) => $"greatest(least(sum({of}), 9223372036854775807), -9223372036854775808)::bigint";
        return new(month, await t.One<DateTimeOffset?>("select report_to from till.sales"), [.. (await t.Many<SumLine>($"""
            with one as (select no, country, currency, sum(cents) as cents, sum(tax) as tax, sum(back) as back, sum(shop_cents) as shop_cents, sum(shop_tax) as shop_tax, sum(shop_back) as shop_back from (
                select id::text as no, country, currency, cents, tax, case state when 'back' then cents else part_cents end as back, 0 as shop_cents, 0 as shop_tax, 0 as shop_back from till.orders where charged_at >= @from and charged_at < @to
                union all select order_no, country, currency, 0, 0, 0, cents, tax, back from till.said where charged >= @from and charged < @to) x group by no, country, currency)
            select country, currency, {Sum("cents")} as charged, {Sum("tax")} as tax, {Sum("back")} as back, {Sum("shop_cents")} as shopcharged, {Sum("shop_tax")} as shoptax, {Sum("shop_back")} as shopback,
              coalesce((array_agg(no order by no) filter (where (cents, tax, back) is distinct from (shop_cents, shop_tax, shop_back)))[1:50], array[]::text[]) as which
            from one group by country, currency order by country, currency
            """, new { from, to = from.AddMonths(1) })).Select(l => new SumRow(l.Country, l.Currency, l.Charged, l.Tax, l.Back, l.ShopCharged, l.ShopTax, l.ShopBack, l.Which))]);
    }

    /// <summary>A row as the database gives it: a list among its columns fits only a property, not the constructor of <see cref="SumRow"/>.</summary>
    sealed class SumLine
    {
        public string Country { get; init; } = ""; public string Currency { get; init; } = ""; public string[] Which { get; init; } = [];
        public long Charged { get; init; } public long Tax { get; init; } public long Back { get; init; } public long ShopCharged { get; init; } public long ShopTax { get; init; } public long ShopBack { get; init; }
    }
    /// <summary>TILL-9: do the books add up? One question, so that everything is seen at one moment. Null = yes.</summary>
    public static Task<string?> Check(Tx t) => t.One<string>("""
        select string_agg(wrong, '; ') from (
        select 'lot ' || l.id || ' does not add up' as wrong from till.lot l left join
            (select p.lot, sum(p.coins) as used from till.part p join till.spending s on s.id = p.spending where s.ended is null group by p.lot) u on u.lot = l.id
            where l.free + coalesce(u.used, 0) <> case when l.gone then 0 else l.size end
        union all select 'spending ' || s.id || ' does not add up' from till.spending s left join (select spending, sum(coins) as paid from till.part group by spending) p on p.spending = s.id where s.coins <> coalesce(p.paid, 0)
        union all select 'spending ' || s.id || ' took coins of somebody else' from till.spending s join till.part p on p.spending = s.id join till.lot l on l.id = p.lot where l.account <> s.account
        union all select 'order ' || o.id || ' does not fit its lot' from till.orders o left join till.lot l on l.id = o.id
            where case o.state when 'paid' then l.id is null or l.gone or not l.bought or l.size <> o.coins or l.account <> o.account when 'back' then l.id is not null and not l.gone else l.id is not null end
        union all select 'lot ' || l.id || ' was found on no day' from till.lot l where l.found and not exists (select from till.found f where f.lot = l.id and f.account = l.account and f.coins = l.size)
        union all select 'lot ' || l.id || ' has no order' from till.lot l where l.bought and not exists (select from till.orders o where o.id = l.id)
        union all select 'common purchase ' || c.id || ' is ' || c.state || ' and does not fit its shares' from till.common c left join (select common, count(*) as n, count(*) filter (where held) as held, sum(coins) as paid from till.spending where common is not null and ended is null group by common) s on s.common = c.id
            where case c.state when 'open' then coalesce(s.n, 0) <> coalesce(s.held, 0) or s.n >= (select count(*) from till.common_who w where w.common = c.id) when 'whole' then s.n is distinct from (select count(*) from till.common_who w where w.common = c.id) or s.held <> 0 or s.paid <> c.coins else s.n is not null end
        union all select 'share ' || s.id || ' is not what he was to pay' from till.spending s left join till.common_who w on w.common = s.common and w.account = s.account where s.common is not null and s.coins is distinct from w.coins
        union all select 'share ' || s.id || ' lies there with coins that are frozen' from till.spending s join till.part p on p.spending = s.id join till.lot l on l.id = p.lot where s.held and (l.hold is not null or l.gone)
        limit 10) x
        """, null, 60);

    // ---------------------------------------------------------------- after a restore

    /// <summary>One line of the journal once more. An act on something nobody knows (the journal itself was damaged) is kept for staff and holds up nothing.</summary>
    public static async Task Again(Tx t, Entry a)
    {
        T Of<T>() => System.Text.Json.JsonSerializer.Deserialize<T>(a.Body, JournalFile.Form)!;
        async Task<bool> Known(string id, string table = "orders")
        {
            if (await t.One<bool>($"select exists (select from till.{table} where id = @id)", new { id = long.Parse(id) })) return true;
            await Strange(t, id, "journal: " + a.Kind + " without its order"); return false;
        }
        async Task<bool> There(Part[] parts)
        {
            foreach (var p in parts) if (!await Known(p.Lot, "lot")) return false;
            foreach (var p in parts) if (await LotOf(t, long.Parse(p.Lot)) is not { } l || l.Free < p.Coins) { await Strange(t, p.Lot, "journal: spent more than was there"); return false; }
            return true;
        }
        async Task<bool> Begun(Guid common) { if (await Common(t, common) is { State: "open" }) return true; await Strange(t, common.ToString("N"), "journal: " + a.Kind + " without its common purchase"); return false; }
        switch (a.Kind)
        {
            case "asked": await SetAsked(t, Of<AskedEntry>(), a.At); break;
            case "paid": { var e = Of<PaidEntry>(); if (await Known(e.Order)) await SetPaid(t, e, a.At); break; }
            case "failed": { var e = Of<FailedEntry>(); if (await Known(e.Order)) await SetFailed(t, e); break; }
            case "spent": { var e = Of<SpentEntry>(); if (await There(e.Parts)) await SetSpent(t, e, a.At); break; }
            case "common": { var e = Of<CommonEntry>(); if (await There(e.Parts)) await SetCommon(t, e, a.At); break; }
            case "joined": { var e = Of<JoinedEntry>(); if (!await Begun(e.Common) || !await There(e.Parts)) break;
                if (await Pays(t, e.Common, e.Account)) await Strange(t, e.Common.ToString("N"), "journal: a second share of the same person"); else await SetJoined(t, e, a.At); break; }
            case "again": break;        // only its number counts
            case "left": await SetLeft(t, Of<LeftEntry>(), a.At); break;
            case "void": { var e = Of<VoidEntry>(); if (await Begun(e.Common)) await SetVoid(t, e, a.At); break; }
            case "hold": { var e = Of<HoldEntry>(); if (await Known(e.Order)) await SetHold(t, e, a.At); break; }
            case "doubt": { var e = Of<DoubtEntry>(); if (await Known(e.Order)) await SetDoubt(t, e, a.At); break; }
            case "free": { var e = Of<FreeEntry>(); if (await Known(e.Order)) await SetFree(t, e); break; }
            case "back": { var e = Of<BackEntry>(); if (await Known(e.Order)) await SetBack(t, e, a.At); break; }
            case "lock": { var e = Of<LockEntry>(); if (await Known(e.Order)) await SetLock(t, e, a.At); break; }
            case "unlock": { var e = Of<UnlockEntry>(); if (await Known(e.Order)) await SetUnlock(t, e); break; }
            case "sales": await SetSales(t, Of<SalesEntry>()); break;
            case "shut": await SetShut(t, Of<ShutEntry>(), a.At); break;
            case "let": break;                                                   // an hour that is over; whoever still wants it says so again
            case "gift": await SetGift(t, Of<GiftEntry>(), a.At); break;
            case "seen": await SetSeen(t, Of<SeenEntry>()); break;
            case "found": await SetFound(t, Of<FoundEntry>(), a.At); break;
            default: throw new InvalidOperationException($"the journal has an act this program does not know: {a.Kind}");
        }
    }
}

/// <summary>After the journal was played: the shop is asked about everything that was under way, and nothing is on sale before the books were checked.</summary>
public sealed class Replay : IReplay
{
    public string Acts => "orders, coins and refunds";
    /// <summary>OUT-3: also the changes that nobody knows any more had lower numbers.</summary>
    /// <remarks>What was lost is written before the acts: a payback among them is told like one that comes afterwards.</remarks>
    /// <remarks>Whatever our books know at this moment is from before the loss, also when another clock ran ahead of this one.</remarks>
    public Task NewLife(Tx t, long life, bool lost) => t.Do("update till.out set first = @first, last = @first, lost = case when @lost then greatest(@Now, (select max(made) from till.orders), (select max(made) from till.common)) else lost end", new { first = life << 32, lost, t.Now });
    public Task Again(Tx t, Entry act) => Books.Again(t, act);
    public async Task<string> Done(Tx t, bool lost)
    {
        var n = await t.Do("update till.orders o set ask_at = @Now, asks = 0 where state = 'asked' or exists (select from till.lot l where l.id = o.id and (l.hold = 'wish' or l.hold_why = 'many-backs'))", new { t.Now });
        // a hole in the shop's report that the backup knows stays known: the first reading begins there
        await t.Do("update till.sales set until = null, checked = null, heard = null, let_until = null, why = case when why = 'staff' then why else 'restored' end");
        return $"{n} orders to ask the shop about" + (await t.One<bool>("select coalesce(max(price_no), 0) > (select coalesce(max(no), 0) from till.price) from till.orders") ? "; the newest price table is missing, nothing is sold until it is put in again" : "");
    }
}
