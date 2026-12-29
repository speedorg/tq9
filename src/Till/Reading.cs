using Online.Contract;
using Online.Shell;

namespace Online.Till;


// Looking at the books, and playing the journal again (TILL-8, 9)
public sealed partial class Books
{
    // ---------------------------------------------------------------- reading and checking

    public static async Task<string> StateOf(Tx t, long id, Guid account) =>
        await t.One<string>("select state from till.orders where id = @id and account = @account", new { id, account }) ?? throw new Refuse(Refusals.NoSuchOrder, 404);
    /// <summary>TILL-9: the end of the permission. No longer than the shop was heard, whoever wrote the row and whenever.</summary>
    const string Until = "case when until is not null and heard is not null then least(until, heard + interval '36 hours') end";
    public static Task<bool> SalesOpen(Tx t) => t.One<bool>($"select coalesce({Until} > @Now, false) from till.sales", new { t.Now });
    public static async Task<TillAnswer> State(Tx t)
    {
        var (until, why, stuck) = await t.One<(DateTimeOffset?, string?, DateTimeOffset?)>($"select {Until}, why, stuck from till.sales");
        var held = await t.Many<(long Id, Guid Account, string Hold, string? Why, long Size, long Cents, long Back, int Asks, string? Said, string? Currency)>("select l.id, l.account, l.hold, l.hold_why, l.size, o.cents, o.part_cents, o.asks, o.back_why, o.currency from till.lot l join till.orders o on o.id = l.id where l.hold is not null order by l.made limit 200");
        var odd = (await t.Many<(long Id, string Word)>("select order_id, word from till.doubt where not judged and order_id = any(@ids)", new { ids = held.Select(l => l.Id).ToArray() })).ToLookup(x => x.Id, x => x.Word);
        return new(until, why, await t.One<long>("select count(*) from till.orders where ask_at is not null"), [.. held.Select(l => new HeldLot(l.Id.ToString(), l.Account.ToString(), l.Hold, l.Why, l.Size, l.Cents, l.Back, l.Asks, [.. odd[l.Id]], l.Said, l.Currency))],
            [.. (await t.Many<(string No, string Said, DateTimeOffset At)>("select order_no, said, at from till.strange order by at desc limit 200")).Select(x => new StrangeWord(x.No, x.Said, x.At))], stuck,
            [.. await t.Many<string>("""
                with recursive had as ((select sku from till.spending where ended is null order by sku limit 1)
                    union all select (select s.sku from till.spending s where s.ended is null and s.sku > had.sku order by s.sku limit 1) from had where had.sku is not null)
                select sku from had where sku is not null and not exists (select from till.thing g where g.sku = had.sku) limit 200
                """)], await Backs(t), await t.One<long?>(InForce), await Missing(t) ? true : null, await WhatIsShut(t),
            await t.One<DateTimeOffset?>("select min(at) from till.change where n > (select fetched from till.out) and at < @before", new { before = t.Now.AddMinutes(-10) }));
    }

    /// <summary>TILL-25: how it stands, and once the money went back the receipt, the same one whenever he asks.</summary>
    public static async Task<OrderAnswer> Answer(Tx t, long id, Guid account) => new(id.ToString(), await StateOf(t, id, account), (await Receipts(t, account, id)).GetValueOrDefault(id));
    static async Task<Dictionary<long, Receipt>> Receipts(Tx t, Guid account, long? id = null) =>
        (await t.Many<(long Id, DateTimeOffset At, long Cents, string? Currency)>("select id, back_at, cents, currency from till.orders where account = @account and state = 'back' and (@id::bigint is null or id = @id)", new { account, id })).ToDictionary(r => r.Id, r => new Receipt(r.Id.ToString(), r.At, r.Cents, r.Currency));

    public async Task<PurseAnswer> Purse(Tx t, Guid account)
    {
        var orders = await t.Many<Order>(OrderRow + " where account = @account and (state <> 'failed' or made > @from) order by made desc, id", new { account, from = t.Now.AddDays(-30) }); var lots = await t.Many<Lot>(LotRow + " where account = @account and not gone order by made, id", new { account });
        var odd = await t.Many<long>("select distinct d.order_id from till.doubt d join till.orders o on o.id = d.order_id where o.account = @account and o.state = 'failed' and not d.judged", new { account });
        var things = await t.Many<(Guid Id, string Sku, long Coins, DateTimeOffset Made)>("select id, sku, coins, made from till.spending where account = @account and ended is null and not held order by made desc, id", new { account });
        var hangs = (await t.Many<(long Lot, string Id)>("select p.lot, s.id::text from till.spending s join till.part p on p.spending = s.id join till.lot l on l.id = p.lot where s.account = @account and s.ended is null and l.bought order by s.made, s.id", new { account })).ToLookup(x => x.Lot, x => x.Id);
        var receipts = await Receipts(t, account);
        DateTimeOffset? Until(Order o) => lots.FirstOrDefault(l => l.Id == o.Id) is { Hold: null, Denied: false } && o.Made >= t.Now.AddDays(-set.WishDays) ? o.Made.AddDays(set.WishDays) : null;       // the same rule as in Wish
        var (waits, more) = await Waiting(t, account);
        return new(lots.Where(l => l.Hold == null).Sum(l => l.Free), lots.Where(l => l.Hold != null).Sum(l => l.Free), [.. things.Select(x => new PurseThing(x.Id.ToString(), x.Sku, x.Coins, x.Made))],
            [.. orders.Select(o => new PurseOrder(o.Id.ToString(), o.Pack, o.Coins, o.Cents, o.State, lots.FirstOrDefault(l => l.Id == o.Id)?.Hold ?? (odd.Contains(o.Id) ? "staff" : null), o.Made, Until(o), [.. hangs[o.Id]], receipts.GetValueOrDefault(o.Id), o.Currency))], waits, more, await t.One<long>("select " + LooksNumber, new { account }),
            await t.One<long>("select coalesce(sum(coins), 0)::bigint from till.spending where account = @account and held", new { account }), await SharesOf(t, account));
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
        union all select 'lot ' || l.id || ' has no order' from till.lot l where l.bought and not exists (select from till.orders o where o.id = l.id)
        union all select 'lot ' || l.id || ' was found on no day' from till.lot l where l.found and not exists (select from till.found f where f.lot = l.id and f.account = l.account and f.coins = l.size)
        union all select 'common purchase ' || c.id || ' is ' || c.state || ' and does not fit its shares' from till.common c left join (select common, count(*) as n, count(*) filter (where held) as held, sum(coins) as paid from till.spending where common is not null and ended is null group by common) s on s.common = c.id
            where case c.state when 'open' then coalesce(s.n, 0) <> coalesce(s.held, 0) or s.n >= (select count(*) from till.common_who w where w.common = c.id) when 'whole' then s.n is distinct from (select count(*) from till.common_who w where w.common = c.id) or s.held <> 0 or s.paid <> c.coins else s.n is not null end
        union all select 'share ' || s.id || ' is not what he was to pay' from till.spending s left join till.common_who w on w.common = s.common and w.account = s.account where s.common is not null and s.coins is distinct from w.coins
        union all select 'share ' || s.id || ' lies there with coins that are frozen' from till.spending s join till.part p on p.spending = s.id join till.lot l on l.id = p.lot where s.held and (l.hold is not null or l.gone)
        limit 10) x
        """, null, 65);      // the limit of the database (60 s) comes first and says what it was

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
            case "again": await SetAgain(t, Of<AgainEntry>()); break;
            case "left": await SetLeft(t, Of<LeftEntry>(), a.At); break;
            case "void": { var e = Of<VoidEntry>(); if (await Begun(e.Common)) await SetVoid(t, e, a.At); break; }
            case "hold": { var e = Of<HoldEntry>(); if (await Known(e.Order)) await SetHold(t, e, a.At); break; }
            case "doubt": { var e = Of<DoubtEntry>(); if (await Known(e.Order)) await SetDoubt(t, e, a.At); break; }
            case "free": { var e = Of<FreeEntry>(); if (await Known(e.Order)) await SetFree(t, e); break; }
            case "back": { var e = Of<BackEntry>(); if (await Known(e.Order)) await SetBack(t, e, a.At); break; }
            case "lock": { var e = Of<LockEntry>(); if (await Known(e.Order)) await SetLock(t, e, a.At); break; }
            case "unlock": { var e = Of<UnlockEntry>(); if (await Known(e.Order)) await SetUnlock(t, e); break; }
            case "shut": await SetShut(t, Of<ShutEntry>(), a.At); break;
            case "found": await SetFound(t, Of<FoundEntry>(), a.At); break;
            case "seen": await SetSeen(t, Of<SeenEntry>()); break;
            case "sales": await SetSales(t, Of<SalesEntry>()); break;
            case "let": break;                                                   // an hour that is over; whoever still wants it says so again
            case "gift": await SetGift(t, Of<GiftEntry>(), a.At); break;
            default: throw new InvalidOperationException($"the journal has an act this program does not know: {a.Kind}");
        }
    }
}

/// <summary>After the journal was played: the shop is asked about everything that was under way, and nothing is on sale before the books were checked.</summary>
public sealed class Replay : IReplay
{
    public string Acts => "orders, coins, refunds and what staff shut";
    public Task NewLife(Tx t, long life, bool lost) => Books.NewLife(t, life, lost);
    public Task Again(Tx t, Entry act) => Books.Again(t, act);
    public async Task<string> Done(Tx t, bool lost)
    {
        var n = await t.Do("update till.orders o set ask_at = @Now, asks = 0 where state = 'asked' or exists (select from till.lot l where l.id = o.id and (l.hold = 'wish' or l.hold_why = 'many-backs'))", new { t.Now });
        await t.Do("update till.sales set until = null, checked = null, heard = null, holed = false, let_until = null, why = case when why = 'staff' then why else 'restored' end");
        return $"{n} orders to ask the shop about" + await Books.TableMissing(t);
    }
}
