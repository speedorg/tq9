using Online.Contract;
using Online.Shell;

namespace Online.Till;

// ---- the lines of the journal: a refund can be worked out from them alone (TILL-8)
public sealed record Part(string Lot, long Coins);
public sealed record AskedEntry(string Order, Guid Account, Guid Request, string Pack, long Coins, long Cents);
public sealed record PaidEntry(string Order);
public sealed record SpentEntry(Guid Id, Guid Account, Guid Request, string Thing, long Coins, Part[] Parts);
public sealed record HoldEntry(string Order, string Hold, string? Why, long PartCents, string? By, bool Denied = false);
/// <summary>A word of the shop that cannot be true, about money that went back.</summary>
public sealed record DoubtEntry(string Order, string Word);
public sealed record FreeEntry(string Order, bool Denied, string? By);
public sealed record BackEntry(string Order, string How);
public sealed record GiftEntry(string Lot, Guid Account, long Coins, string By, string Reason);
public sealed record ExtraEntry(string Order, string Campaign, string Lot, Guid Account, long Coins);
public sealed record VoucherEntry(string Code, long Coins, string By);
public sealed record UsedEntry(string Code, Guid Account, string Lot, long Coins);
public sealed record SalesEntry(string Till, bool Open, string By);
public sealed record LetEntry(string Till, string By);

/// <summary>Who has how many coins, from which order, and what they became. Every act holds the purse of the person first.</summary>
public sealed class Books(TillSettings set)
{
    public sealed record Order(long Id, Guid Account, Guid Request, string Pack, long Coins, long Cents, string State, DateTimeOffset Made, long PartCents);
    public sealed record Lot(long Id, Guid Account, bool Bought, long Size, long Free, string? Hold, string? HoldWhy, bool Denied, bool Gone, DateTimeOffset Made);
    const string OrderRow = "select id, account, request, pack, coins, cents, state, made, part_cents as partcents from till.orders";
    const string LotRow = "select id, account, bought, size, free, hold, hold_why as holdwhy, denied, gone, made from till.lot";

    static async Task Hold(Tx t, Guid account)
    {
        await t.Do("insert into till.purse (account) values (@account) on conflict do nothing", new { account });
        await t.One<Guid>("select account from till.purse where account = @account for update", new { account });
    }
    /// <summary>The order, with the purse of its owner held.</summary>
    static async Task<Order?> Held(Tx t, long id)
    {
        if (await t.One<Guid?>("select account from till.orders where id = @id", new { id }) is not { } owner) return null;
        await Hold(t, owner); return await t.One<Order>(OrderRow + " where id = @id", new { id });
    }
    /// <summary>His coins, and those under way.</summary>
    static Task<long> Has(Tx t, Guid account) => t.One<long>("select ((select coalesce(sum(free), 0) from till.lot where account = @account) + (select coalesce(sum(coins), 0) from till.orders where account = @account and state = 'asked'))::bigint", new { account });
    static Task<Lot?> LotOf(Tx t, long id) => t.One<Lot>(LotRow + " where id = @id", new { id });
    static long Number(string s) => long.TryParse(s, out var n) && n > 0 ? n : throw new Refuse(Refusals.NoSuchOrder, 404);

    // ---------------------------------------------------------------- buying

    /// <summary>TILL-1, 2: the order is written, here and in the journal, before the shop hears of it. The same request again is the same order.</summary>
    public async Task<Order> Buy(Tx t, Guid account, Guid request, string pack, long cents, long life)
    {
        await Hold(t, account);
        if (await t.One<Order>(OrderRow + " where account = @account and request = @request", new { account, request }) is { } had)
            return had.Pack == pack && had.Cents == cents ? had : throw new Refuse(Refusals.BadRequest);
        if (!await SalesOpen(t)) throw new Refuse(Refusals.SalesShut, 503) { RetryAfter = 60 };
        if (await t.One<(long Coins, long Cents)?>("select coins, cents from till.pack where sku = @pack and for_sale", new { pack }) is not { } p) throw new Refuse(Refusals.NoSuchWare, 404);
        if (p.Cents != cents) throw new Refuse(Refusals.PriceChanged, 409);
        if (await t.One<long>("select count(*) from till.orders where account = @account and state = 'asked'", new { account }) >= 5) throw new Refuse(Refusals.TooMany);
        if (await Has(t, account) + p.Coins > set.MostCoins) throw new Refuse(Refusals.PurseFull);
        for (var turn = 0; ; turn++)
        {
            var id = Fresh(t, life);
            if (await t.One<bool>("select exists (select from till.orders where id = @id) or exists (select from till.lot where id = @id)", new { id })) { if (turn > 9) throw new InvalidOperationException("no free order number"); continue; }
            var e = new AskedEntry(id.ToString(), account, request, pack, p.Coins, p.Cents);
            await t.Journal("asked", e); await SetAsked(t, e, t.Now); return (await t.One<Order>(OrderRow + " where id = @id", new { id }))!;
        }
    }
    /// <summary>The number of our life stands in the upper half: a number given in a life that was lost never comes again. Orders are even, gifts odd: the two never meet, though each is looked up in its own table.</summary>
    static long Fresh(Tx t, long life, bool gift = false) => life is >= 0 and < int.MaxValue - 1 ? life + 1 << 32 | BitConverter.ToUInt32(t.Chance.Bytes(4)) & ~1u | (gift ? 1u : 0) : throw new InvalidOperationException("the number of the life is out of range");
    static async Task SetAsked(Tx t, AskedEntry e, DateTimeOffset made)
    {
        await Hold(t, e.Account);
        await t.Do("insert into till.orders (id, account, request, pack, coins, cents, state, made, ask_at) values (@id, @Account, @Request, @Pack, @Coins, @Cents, 'asked', @made, @at)",
            new { id = long.Parse(e.Order), e.Account, e.Request, e.Pack, e.Coins, e.Cents, made, at = made.AddSeconds(5) });
    }

    /// <summary>TILL-3 to 5, 9: what the shop says now becomes true here, once. Every road ends here: its answer, our question, its report.</summary>
    /// <returns>True when it is a word about money that fits our order. Nothing may be freed after any other word.</returns>
    public async Task<bool> Hear(Tx t, ShopOrder said, long life)
    {
        if (!long.TryParse(said.Order, out var id) || await Held(t, id) is not { } o) { await Strange(t, said.Order, $"{said.State} {said.Cents}: an order we do not know"); return false; }
        if (said.State is "charged" && (said.Cents, said.BackCents) != (o.Cents, 0) || said.State is "back" && (said.Cents, said.BackCents) != (o.Cents, o.Cents) || said.State is "part" && (said.Cents != o.Cents || said.BackCents < 1 || said.BackCents >= o.Cents)) return await Odd(t, o, said);
        switch (said.State)
        {
            case not ("charged" or "part" or "back") when said.BackCents != 0: return await Odd(t, o, said);
            case "none" when o.State == "asked" && o.Made < t.Now.AddHours(-1):
            case "begun" when o.State == "asked" && o.Made < t.Now.AddDays(-1):
            case "failed" when o.State == "asked":
                await t.Do("update till.orders set state = 'failed', ask_at = null where id = @id", new { id }); return false;      // charged later all the same? then it still counts
            case "none" or "begun" or "failed": if (o.State == "paid" && (said.State != "begun" || o.Made < t.Now.AddHours(-1))) await Strange(t, said.Order, said.State + ", but it is paid for here"); return false;
            case "charged": await Paid(t, o); await Extra(t, o, life); break;
            case "part":
                await Paid(t, o);
                if (said.BackCents > o.PartCents && await LotOf(t, id) is { Gone: false } l)
                {
                    // a wish goes on, and money that went back whole stays frozen for that: only the sum is noted
                    var stays = l.Hold == "wish" || l.HoldWhy == "many-backs";
                    var h = new HoldEntry(said.Order, stays ? l.Hold! : "staff", stays ? l.HoldWhy : "part-refund", said.BackCents, null); await t.Journal("hold", h); await SetHold(t, h);
                }
                break;
            case "back": await Back(t, o); return true;
            default: await Strange(t, said.Order, "a word we do not know: " + said.State); return false;
        }
        await Quiet(t, id); return true;
    }
    /// <summary>TILL-4: a word that cannot belong to our order. A person reads it; nothing is booked and nothing freed. An open order ends, so it blocks nobody's limit (paid all the same? then the right word still counts).
    /// If it speaks of money that went back, the doubt stays with the order, whatever comes after, until a person has judged this very word. The sum itself is not kept as if it were true.</summary>
    static async Task<bool> Odd(Tx t, Order o, ShopOrder said)
    {
        await Strange(t, said.Order, $"{said.State}: {said.Cents} cents, {said.BackCents} of them back. Our order is {o.Cents}");
        await t.Do("update till.orders set state = 'failed' where id = @Id and state = 'asked'", new { o.Id }); await Quiet(t, o.Id);
        var e = new DoubtEntry(said.Order, $"{said.State} {said.Cents} {said.BackCents}");
        if ((said.State != "charged" || said.BackCents != 0) && o.State != "back" && !await t.One<bool>("select exists (select from till.doubt where order_id = @Id and word = @Word)", new { o.Id, e.Word })) { await t.Journal("doubt", e); await SetDoubt(t, e); }
        return false;
    }
    static async Task SetDoubt(Tx t, DoubtEntry e)
    {
        var id = long.Parse(e.Order); await t.Do("insert into till.doubt (order_id, word) values (@id, @Word) on conflict do nothing", new { id, e.Word });
        await t.Do("update till.orders set state = 'failed', ask_at = null where id = @id and state = 'asked'", new { id });
        await t.Do("update till.lot set hold = 'staff', hold_why = 'odd-word' where id = @id and hold is null and not gone", new { id });
    }
    const string Unjudged = "exists (select from till.doubt where order_id = @id and not judged)";
    static Task<List<string>> Doubts(Tx t, long id) => t.Many<string>("select word from till.doubt where order_id = @id and not judged", new { id });
    /// <summary>Nothing more to ask the shop, unless a wish still waits.</summary>
    static Task Quiet(Tx t, long id) => t.Do("update till.orders set ask_at = null where id = @id and not exists (select from till.lot l where l.id = orders.id and l.hold = 'wish')", new { id });
    static async Task Paid(Tx t, Order o)
    {
        if (o.State is "paid" or "back") return;             // heard before; "back" is the last word
        var e = new PaidEntry(o.Id.ToString()); await t.Journal("paid", e); await SetPaid(t, e, t.Now);
    }
    static async Task SetPaid(Tx t, PaidEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        if (await t.Do("update till.orders set state = 'paid' where id = @id and state in ('asked', 'failed')", new { id }) == 1)
            await t.Do("insert into till.lot (id, account, bought, size, free, made, hold, hold_why) select id, account, true, coins, coins, @at, case when " + Unjudged + " then 'staff' end, case when " + Unjudged + " then 'odd-word' end from till.orders where id = @id", new { id, at });
    }
    public static Task Strange(Tx t, string order, string said) =>
        t.Do("insert into till.strange (order_no, said, at) values (@order, @said, @Now) on conflict do nothing", new { order = order.Length > 40 ? order[..40] : order, said, t.Now });

    // ---------------------------------------------------------------- spending

    /// <summary>TILL-6: a thing for coins, once per request, whole, oldest lot first. Whoever asks says how much it may cost at most.</summary>
    public async Task<SpendAnswer> Spend(Tx t, Guid account, Guid request, string thing, long most)
    {
        await Hold(t, account);
        if (await t.One<(Guid Id, string Sku, long Coins, DateTimeOffset? Ended)?>("select id, sku, coins, ended from till.spending where account = @account and request = @request", new { account, request }) is { } had)
            return had.Sku == thing ? new(had.Id.ToString(), had.Coins, true, had.Ended) : throw new Refuse(Refusals.BadRequest);
        if (await t.One<long?>("select coins from till.thing where sku = @thing and for_sale", new { thing }) is not { } price) throw new Refuse(Refusals.NoSuchWare, 404);
        if (price > most) throw new Refuse(Refusals.PriceChanged, 409);
        var parts = new List<Part>(); var need = price;
        foreach (var l in await t.Many<Lot>(LotRow + " where account = @account and hold is null and free > 0 order by made, id", new { account }))
        {
            var take = Math.Min(l.Free, need); parts.Add(new(l.Id.ToString(), take)); need -= take; if (need == 0) break;
        }
        if (need > 0) throw new Refuse(Refusals.NotEnough);
        var e = new SpentEntry(t.Chance.Id(), account, request, thing, price, [.. parts]);
        await t.Journal("spent", e); await SetSpent(t, e, t.Now); return new(e.Id.ToString(), price, false, null);
    }
    static async Task SetSpent(Tx t, SpentEntry e, DateTimeOffset made)
    {
        await Hold(t, e.Account);
        await t.Do("insert into till.spending (id, account, request, sku, coins, made) values (@Id, @Account, @Request, @Thing, @Coins, @made)", new { e.Id, e.Account, e.Request, e.Thing, e.Coins, made });
        foreach (var p in e.Parts)
        {
            var lot = long.Parse(p.Lot);
            if (await t.Do("update till.lot set free = free - @Coins where id = @lot and not gone", new { p.Coins, lot }) != 1) throw new InvalidOperationException($"lot {lot} is not there");
            await t.Do("insert into till.part (spending, lot, coins) values (@Id, @lot, @Coins)", new { e.Id, lot, p.Coins });
        }
    }

    // ---------------------------------------------------------------- giving back

    /// <summary>TILL-7: the lot is frozen and the wish written, here and in the journal; only then the shop is called. Nothing is given back on any other road.</summary>
    public async Task Wish(Tx t, long id, Guid? account, string? by, Guid? request = null)
    {
        if (await Held(t, id) is not { } o || account is { } a && a != o.Account) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (request is { } r && await t.Did(r, "hold", "order", id.ToString()) || o.State == "back") return;       // sent late once more: it does not wish again after a no
        if (await LotOf(t, id) is not { } l) throw new Refuse(Refusals.NotPaid, 409);
        if (l.Hold == "wish" && by == null) return;
        if (l.Hold != null && by == null) throw new Refuse(Refusals.Frozen, 409);
        if (by == null && (l.Denied || o.Made < t.Now.AddDays(-set.WishDays))) throw new Refuse(Refusals.TooLate, 409);
        var e = new HoldEntry(id.ToString(), "wish", null, o.PartCents, by); await t.Journal("hold", e, request); await SetHold(t, e);
        await t.Do("update till.orders set ask_at = @at, asks = 0 where id = @id", new { id, at = by == null ? t.Now.AddSeconds(set.ShopSeconds * 4) : t.Now });       // his own request calls the shop at once; the queue only if that dies
    }
    static async Task SetHold(Tx t, HoldEntry e)
    {
        var id = long.Parse(e.Order);
        await t.Do("update till.lot set wishes = wishes + case when @Hold = 'wish' and (hold is distinct from 'wish' or @By::text is not null) then 1 else 0 end, hold = @Hold, hold_why = @Why, denied = denied or @Denied where id = @id and not gone", new { id, e.Hold, e.Why, e.Denied, e.By });
        await t.Do("update till.orders set part_cents = greatest(part_cents, @PartCents), ask_at = case when @Hold = 'wish' then ask_at end where id = @id", new { id, e.PartCents, e.Hold });
    }
    /// <summary>The shop said no for good: the coins are free again, and he cannot wish it a second time. If a part went back before, a person looks at it again.</summary>
    /// <param name="wish">Which wish it is an answer to: a late one ends no newer wish.</param>
    public async Task Deny(Tx t, long id, int wish)
    {
        if (await Held(t, id) is not { } o || await LotOf(t, id) is not { Hold: "wish" } || await t.One<int>("select wishes from till.lot where id = @id", new { id }) != wish) return;
        // one line, not two: half of it would free coins whose money is partly gone
        if (o.PartCents > 0 || (await Doubts(t, id)).Count > 0) { var h = new HoldEntry(id.ToString(), "staff", o.PartCents > 0 ? "part-refund" : "odd-word", o.PartCents, null, true); await t.Journal("hold", h); await SetHold(t, h); }
        else { var e = new FreeEntry(id.ToString(), true, null); await t.Journal("free", e); await SetFree(t, e); }
    }
    static async Task SetFree(Tx t, FreeEntry e)
    {
        var id = long.Parse(e.Order);
        await t.Do("update till.lot set hold = null, hold_why = null, denied = denied or @Denied where id = @id and not gone", new { id, e.Denied }); await Quiet(t, id);
        if (e.By != null) await t.Do("update till.doubt set judged = true where order_id = @id", new { id });
    }

    /// <summary>TILL-5, 10: the money went back at the shop. Too many of these in one hour, and a person looks first: the lot stays frozen until he says so, however long that takes.</summary>
    async Task Back(Tx t, Order o)
    {
        if (o.State == "back") return;
        var lot = await LotOf(t, o.Id); var how = lot?.Hold == "wish" ? "wish" : "shop";
        if (lot is { Gone: false } && how == "shop")
        {
            await t.Do("select one from till.sales for share");            // counted one after the other; staff may read meanwhile
            if (await t.One<bool>("select (let_until is null or let_until <= @Now) and (@waits or (select count(*) from till.orders where back_how = 'shop' and back_at > @from) >= @MostBacks) from till.sales", new { waits = lot.HoldWhy == "many-backs", t.Now, from = t.Now.AddHours(-1), set.MostBacks }))
            {
                if (lot.HoldWhy != "many-backs") { var h = new HoldEntry(o.Id.ToString(), "staff", "many-backs", o.PartCents, null); await t.Journal("hold", h); await SetHold(t, h); }
                return;
            }
        }
        var e = new BackEntry(o.Id.ToString(), how); await t.Journal("back", e); await SetBack(t, e, t.Now);
    }
    /// <summary>The rest of the lot goes; what it helped to buy ends; other lots get back what they had paid towards it.</summary>
    static async Task SetBack(Tx t, BackEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        if (await t.Do("update till.orders set state = 'back', ask_at = null, back_at = @at, back_how = @How where id = @id and state <> 'back'", new { id, at, e.How }) != 1) return;
        var hit = await t.Many<Guid>("select s.id from till.spending s join till.part p on p.spending = s.id where p.lot = @id and s.ended is null", new { id });
        await t.Do("update till.lot l set free = l.free + x.coins from (select lot, sum(coins)::bigint as coins from till.part where spending = any(@hit) group by lot) x where l.id = x.lot and l.id <> @id and not l.gone", new { hit = hit.ToArray(), id });
        await t.Do("update till.spending set ended = @at where id = any(@hit)", new { hit = hit.ToArray(), at });
        await t.Do("update till.lot set free = 0, gone = true, hold = null, hold_why = null where id = @id", new { id });
    }

    // ---------------------------------------------------------------- extras

    /// <summary>While a campaign runs, a share of the pack comes on top. Campaigns are named by day and all days are those of UTC. A broken coin counts in his favour.</summary>
    static async Task Extra(Tx t, Order o, long life)
    {
        var today = DateOnly.FromDateTime(t.Now.LocalDateTime);
        if (await t.One<(string Name, int Share)?>("select name, share from till.campaign where @today between from_day and to_day order by share desc limit 1", new { today }) is not { } c) return;
        var coins = o.Coins / 100 * c.Share; if (coins == 0) return;
        var e = new ExtraEntry(o.Id.ToString(), c.Name, Fresh(t, life, gift: true).ToString(), o.Account, coins); await t.Journal("extra", e); await SetExtra(t, e, t.Now);
    }
    static async Task SetExtra(Tx t, ExtraEntry e, DateTimeOffset made)
    {
        await SetLot(t, e.Lot, e.Account, e.Coins, made);
        await t.Do("insert into till.extra (order_id, campaign, lot, coins) values (@order, @Campaign, @lot, @Coins)", new { order = long.Parse(e.Order), e.Campaign, lot = long.Parse(e.Lot), e.Coins });
    }
    static Task<int> SetLot(Tx t, string lot, Guid account, long coins, DateTimeOffset made) =>
        t.Do("insert into till.lot (id, account, bought, size, free, made) values (@id, @account, false, @coins, @coins, @made)", new { id = long.Parse(lot), account, coins, made });

    /// <summary>Staff write a voucher; whoever brings the code first gets its coins.</summary>
    public async Task Write(Tx t, string code, long coins, string by, Guid request)
    {
        if (await t.Did(request, "voucher", "code", code)) return;
        if (coins < 1 || coins > set.MostCoins) throw new Refuse(Refusals.BadRequest);
        var e = new VoucherEntry(code, coins, by); await t.Journal("voucher", e, request); await SetVoucher(t, e, t.Now);
    }
    static Task<int> SetVoucher(Tx t, VoucherEntry e, DateTimeOffset made) => t.Do("insert into till.voucher (code, coins, made) values (@Code, @Coins, @made)", new { e.Code, e.Coins, made });
    public async Task<long> Use(Tx t, Guid account, string code, long life)
    {
        await Hold(t, account);
        if (await t.One<long?>("select coins from till.voucher where code = @code", new { code }) is not { } coins) throw new Refuse(Refusals.NoSuchWare, 404);
        if (await t.One<(Guid Account, long Lot)?>("select account, lot from till.voucher_use where code = @code", new { code }) is { } had) return had.Account == account ? coins : throw new Refuse(Refusals.NoSuchWare, 404);
        if (await Has(t, account) + coins > set.MostCoins) throw new Refuse(Refusals.PurseFull);
        var e = new UsedEntry(code, account, Fresh(t, life, gift: true).ToString(), coins); await t.Journal("used", e); await SetUsed(t, e, t.Now); return coins;
    }
    static async Task SetUsed(Tx t, UsedEntry e, DateTimeOffset at)
    {
        await Hold(t, e.Account); await SetLot(t, e.Lot, e.Account, e.Coins, at);
        await t.Do("insert into till.voucher_use (code, account, lot, at) values (@Code, @Account, @lot, @at)", new { e.Code, e.Account, lot = long.Parse(e.Lot), at });
    }
    /// <summary>What he got on top, order by order, newest first.</summary>
    public async Task<ExtrasAnswer> Extras(Tx t, Guid account) => new([.. (await t.Many<(long Order, string Campaign, long Coins)>("select x.order_id, x.campaign, x.coins from till.extra x join till.lot l on l.id = x.lot where l.account = @account order by l.made desc limit 100", new { account })).Select(x => new ExtraCoins(x.Order.ToString(), x.Campaign, x.Coins))]);

    // ---------------------------------------------------------------- staff

    public async Task<string> Gift(Tx t, Guid account, Guid request, long coins, string by, string reason, long life)
    {
        await Hold(t, account);
        if (await t.Did(request, "gift", "account", account)) return (await t.One<string>("select body ->> 'lot' from till.journal where id = @request", new { request }))!;
        if (coins is < 1 or > 1_000_000) throw new Refuse(Refusals.BadRequest);
        if (await Has(t, account) + coins > set.MostCoins) throw new Refuse(Refusals.PurseFull);
        long id; do id = Fresh(t, life, gift: true); while (await t.One<bool>("select exists (select from till.orders where id = @id) or exists (select from till.lot where id = @id)", new { id }));
        var e = new GiftEntry(id.ToString(), account, coins, by, reason); await t.Journal("gift", e, request); await SetGift(t, e, t.Now); return e.Lot;
    }
    static async Task SetGift(Tx t, GiftEntry e, DateTimeOffset made)
    {
        await Hold(t, e.Account);
        await t.Do("insert into till.lot (id, account, bought, size, free, made) values (@id, @Account, false, @Coins, @Coins, @made)", new { id = long.Parse(e.Lot), e.Account, e.Coins, made });
    }
    /// <summary>A person has looked at a lot that was paid back in part and lets it go on. Money that went back whole is never released: "let" books it, or a give-back for this one.</summary>
    /// <param name="back">So many cents he saw go back. More by now = look again.</param>
    /// <param name="doubts">The odd words he saw. Another one by now = look again.</param>
    public async Task Release(Tx t, long id, long back, string[] doubts, string by, Guid request)
    {
        if (await Held(t, id) is not { } o || await LotOf(t, id) is not { } l) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (await t.Did(request, "free", "order", id.ToString())) return;          // sent late once more: it frees no later hold
        if (l.Hold == "wish" || l.HoldWhy == "many-backs") throw new Refuse(Refusals.Frozen, 409);       // the shop was asked already: its answer decides
        if (o.PartCents != back || o.State == "back" || l.Gone || !(await Doubts(t, id)).ToHashSet().SetEquals(doubts)) throw new Refuse(Refusals.AmountChanged, 409);
        var e = new FreeEntry(id.ToString(), false, by); await t.Journal("free", e, request); await SetFree(t, e);
    }
    /// <summary>Staff shut the sales, or open them (then the next check decides). In the journal: a restore must not open what a person shut.</summary>
    public static async Task Sales(Tx t, bool open, string by, Guid request)
    {
        await t.Do("select one from till.sales for update"); if (await t.Did(request, "sales", "till", "till")) return;
        var e = new SalesEntry("till", open, by); await t.Journal("sales", e, request); await SetSales(t, e);
    }
    static Task SetSales(Tx t, SalesEntry e) => t.Do("update till.sales set until = null, checked = null, why = case when @Open then 'opened' else 'staff' end", new { e.Open });
    /// <summary>For one hour more paybacks go through than usual, and those that waited are looked at again.</summary>
    public static async Task Let(Tx t, string by, Guid request)
    {
        await t.Do("select one from till.sales for update"); if (await t.Did(request, "let", "till", "till")) return;         // sent late once more: no second hour
        await t.Journal("let", new LetEntry("till", by), request);
        await t.Do("update till.sales set let_until = @until", new { until = t.Now.AddHours(1) });
        await t.Do("update till.orders set ask_at = @Now, asks = 0 where id in (select id from till.lot where hold_why = 'many-backs')", new { t.Now });
    }

    // ---------------------------------------------------------------- reading and checking

    public static async Task<string> StateOf(Tx t, long id, Guid account) =>
        await t.One<string>("select state from till.orders where id = @id and account = @account", new { id, account }) ?? throw new Refuse(Refusals.NoSuchOrder, 404);
    public static Task<bool> SalesOpen(Tx t) => t.One<bool>("select coalesce(until > @Now, false) from till.sales", new { t.Now });
    public static async Task<TillAnswer> State(Tx t)
    {
        var (until, why) = await t.One<(DateTimeOffset?, string?)>("select until, why from till.sales");
        var held = await t.Many<(long Id, Guid Account, string Hold, string? Why, long Size, long Cents, long Back, int Asks)>("select l.id, l.account, l.hold, l.hold_why, l.size, o.cents, o.part_cents, o.asks from till.lot l join till.orders o on o.id = l.id where l.hold is not null order by l.made limit 200");
        var odd = (await t.Many<(long Id, string Word)>("select order_id, word from till.doubt where not judged and order_id = any(@ids)", new { ids = held.Select(l => l.Id).ToArray() })).ToLookup(x => x.Id, x => x.Word);
        return new(until, why, await t.One<long>("select count(*) from till.orders where ask_at is not null"), [.. held.Select(l => new HeldLot(l.Id.ToString(), l.Account.ToString(), l.Hold, l.Why, l.Size, l.Cents, l.Back, l.Asks, [.. odd[l.Id]]))],
            [.. (await t.Many<(string No, string Said, DateTimeOffset At)>("select order_no, said, at from till.strange order by at desc limit 200")).Select(x => new StrangeWord(x.No, x.Said, x.At))]);
    }

    public async Task<PurseAnswer> Purse(Tx t, Guid account)
    {
        var lots = await t.Many<Lot>(LotRow + " where account = @account and not gone order by made, id", new { account }); var orders = await t.Many<Order>(OrderRow + " where account = @account and (state <> 'failed' or made > @from) order by made desc, id", new { account, from = t.Now.AddDays(-30) });
        var things = await t.Many<(Guid Id, string Sku, long Coins, DateTimeOffset Made)>("select id, sku, coins, made from till.spending where account = @account and ended is null order by made desc, id", new { account });
        return new(lots.Where(l => l.Hold == null).Sum(l => l.Free), lots.Where(l => l.Hold != null).Sum(l => l.Free), [.. things.Select(x => new PurseThing(x.Id.ToString(), x.Sku, x.Coins, x.Made))],
            [.. orders.Select(o => new PurseOrder(o.Id.ToString(), o.Pack, o.Coins, o.Cents, o.State, lots.FirstOrDefault(l => l.Id == o.Id)?.Hold, o.Made))]);
    }
    public async Task<WaresAnswer> Wares(Tx t) => new([.. await t.Many<Pack>("select sku, coins, cents from till.pack where for_sale order by coins, sku")], [.. await t.Many<Thing>("select sku, coins from till.thing where for_sale order by sku")]);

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
        switch (a.Kind)
        {
            case "asked": await SetAsked(t, Of<AskedEntry>(), a.At); break;
            case "paid": { var e = Of<PaidEntry>(); if (await Known(e.Order)) await SetPaid(t, e, a.At); break; }
            case "spent": { var e = Of<SpentEntry>(); foreach (var p in e.Parts) if (!await Known(p.Lot, "lot")) return;
                foreach (var p in e.Parts) if (await LotOf(t, long.Parse(p.Lot)) is not { } l || l.Free < p.Coins) { await Strange(t, p.Lot, "journal: spent more than was there"); return; }
                await SetSpent(t, e, a.At); break; }
            case "hold": { var e = Of<HoldEntry>(); if (await Known(e.Order)) await SetHold(t, e); break; }
            case "doubt": { var e = Of<DoubtEntry>(); if (await Known(e.Order)) await SetDoubt(t, e); break; }
            case "free": { var e = Of<FreeEntry>(); if (await Known(e.Order)) await SetFree(t, e); break; }
            case "back": { var e = Of<BackEntry>(); if (await Known(e.Order)) await SetBack(t, e, a.At); break; }
            case "extra": { var e = Of<ExtraEntry>(); if (await Known(e.Order)) { await Hold(t, e.Account); await SetExtra(t, e, a.At); } break; }
            case "voucher": await SetVoucher(t, Of<VoucherEntry>(), a.At); break;
            case "used": await SetUsed(t, Of<UsedEntry>(), a.At); break;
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
    public string Acts => "orders, coins and refunds";
    public Task NewLife(Tx t, long life) => Task.CompletedTask;
    public Task Again(Tx t, Entry act) => Books.Again(t, act);
    public async Task<string> Done(Tx t)
    {
        var n = await t.Do("update till.orders o set ask_at = @Now, asks = 0 where state = 'asked' or exists (select from till.lot l where l.id = o.id and (l.hold = 'wish' or l.hold_why = 'many-backs'))", new { t.Now });
        await t.Do("update till.sales set until = null, checked = null, heard = null, let_until = null, why = case when why = 'staff' then why else 'restored' end");
        return $"{n} orders to ask the shop about";
    }
}
