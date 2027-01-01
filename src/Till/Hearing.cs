using Online.Contract;
using Online.Shell;

namespace Online.Till;


// What the shop says, and money that goes back (TILL-3 to 5, 7, 8, 10)
public sealed partial class Books
{
    /// <summary>TILL-3 to 5, 9: what the shop says now becomes true here, once. Every road ends here: its answer, our question, its report.</summary>
    /// <returns>True when it is a word about money that fits our order. Nothing may be freed after any other word.</returns>
    public async Task<bool> Hear(Tx t, ShopOrder said)
    {
        said = said with { State = said.State.Length > 40 ? said.State[..40] : said.State, Why = Plain(said.Why), Currency = Plain(said.Currency) };
        if (!long.TryParse(said.Order, out var id) || await Held(t, id) is not { } o) { await Strange(t, said.Order, $"{said.State} {said.Cents}: an order we do not know"); return false; }
        if (o.PriceNo != null && said.State == "charged" && said.BackCents == 0 && (said.Currency == null || said.Tax == null)) { await Strange(t, said.Order, "charged, without its currency or its tax"); return false; }      // a piece is missing: no answer, we ask again
        if (said.State is "charged" or "part" or "back" && !(SameMoney(o, said) && (said.State switch { "charged" => said.BackCents == 0, "back" => said.BackCents == o.Cents, _ => said.BackCents > 0 && said.BackCents < o.Cents }))) return await Odd(t, o, said);
        switch (said.State)
        {
            case not ("charged" or "part" or "back") when said.BackCents != 0: return await Odd(t, o, said);
            case "none" when o.State == "asked" && o.Made < t.Now.AddHours(-1):
            case "begun" when o.State == "asked" && o.Made < t.Now.AddDays(-1):
            case "failed" when o.State == "asked":
                await GiveUp(t, o); return false;      // charged later all the same? then it still counts
            case "none" or "begun" or "failed": if (o.State == "paid" && (said.State != "begun" || o.Made < t.Now.AddHours(-1))) await Strange(t, said.Order, said.State + ", but it is paid for here"); return false;
            case "charged": await Paid(t, o, said); break;
            case "part":
                await Paid(t, o, said); var part = await Because(t, o, said.Why);
                if (said.BackCents > o.PartCents && await LotOf(t, id) is { Gone: false } l)
                {
                    // a wish goes on, and money that went back whole stays frozen for that: only the sum is noted
                    var stays = l.Hold == "wish" || l.HoldWhy == "many-backs";
                    var h = new HoldEntry(said.Order, stays ? l.Hold! : "staff", stays ? l.HoldWhy : "part-refund", said.BackCents, null, Said: part); await t.Journal("hold", h); await SetHold(t, h, t.Now);
                }
                break;
            case "back": var why = await Because(t, o, said.Why); await Back(t, o, why, said); return true;
            case not ("none" or "begun" or "failed") when o.State != "back": return await Odd(t, o, said);
            default: if (said.Why != null) await Because(t, o, said.Why); await Strange(t, said.Order, "a word we do not know: " + said.State); return false;
        }
        await Quiet(t, id); return true;
    }
    /// <summary>TILL-4: a word that cannot belong to our order. A person reads it; nothing is booked and nothing freed. An open order ends, so it blocks nobody's limit (paid all the same? then the right word still counts).
    /// If it speaks of money that went back, the doubt stays with the order, whatever comes after, until a person has judged this very word. The sum itself is not kept as if it were true.</summary>
    async Task<bool> Odd(Tx t, Order o, ShopOrder said)
    {
        var why = said.Why != null || said.BackCents != 0 || said.State is "back" or "part" ? await Because(t, o, said.Why) : null;       // the sums are in doubt, the reason is not
        await Strange(t, said.Order, $"{said.State}: {said.Cents} cents, {said.BackCents} of them back{(o.PriceNo == null ? "" : $", {said.Tax} tax, {said.Currency}")}. Our order is {o.Cents}{(o.Currency == null ? "" : " " + o.Currency)}" + (why == null ? "" : ". Why: " + why));
        if (o.State == "asked") await GiveUp(t, o); await Quiet(t, o.Id);
        var e = new DoubtEntry(said.Order, $"{said.State} {said.Cents} {said.BackCents}" + (o.PriceNo == null || said.Currency == o.Currency ? "" : " " + (said.Currency ?? "?")) + (GoodTax(o, said) ? "" : $" tax {said.Tax}"));
        if ((said.State != "charged" || said.BackCents != 0) && o.State != "back" && !await t.One<bool>("select exists (select from till.doubt where order_id = @Id and word = @Word) or (select count(*) >= 20 from till.doubt where order_id = @Id and not judged)", new { o.Id, e.Word })) { await t.Journal("doubt", e); await SetDoubt(t, e, t.Now); }
        return false;
    }
    static async Task SetDoubt(Tx t, DoubtEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order); await t.Do("insert into till.doubt (order_id, word) values (@id, @Word) on conflict do nothing", new { id, e.Word });
        await t.Do("update till.orders set state = 'failed', ask_at = null where id = @id and state = 'asked'", new { id });
        await t.Do("update till.lot set hold = 'staff', hold_why = 'odd-word' where id = @id and hold is null and not gone", new { id }); await OutOfOpen(t, id, at, his: false);
    }
    const string Unjudged = "exists (select from till.doubt where order_id = @id and not judged)";
    static Task<List<string>> Doubts(Tx t, long id) => t.Many<string>("select word from till.doubt where order_id = @id and not judged", new { id });
    /// <summary>Nothing more to ask the shop, unless a wish still waits.</summary>
    static Task Quiet(Tx t, long id) => t.Do("update till.orders set ask_at = null where id = @id and ask_at is not null and not exists (select from till.lot l where l.id = orders.id and l.hold = 'wish')", new { id });
    async Task Paid(Tx t, Order o, ShopOrder said)
    {
        if (o.State is "paid" or "back") return;             // heard before; "back" is the last word
        var late = o.State == "failed" && await Has(t, o.Account) + o.Coins > set.MostCoins;
        var e = new PaidEntry(o.Id.ToString(), late ? true : null, TaxOf(o, said), When(said)); await t.Journal("paid", e); await SetPaid(t, e, t.Now);
    }
    static async Task SetPaid(Tx t, PaidEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order); var back = e.Back == true && (await Doubts(t, id)).Count == 0;       // a doubt goes first: a person looks
        if (await t.Do("update till.orders set state = 'paid', tax = @Tax, charged_at = @Charged, ask_at = case when @back then @at else ask_at end, asks = case when @back then 0 else asks end where id = @id and state in ('asked', 'failed')", new { id, back, e.Tax, e.Charged, at }) != 1) return;
        await t.Do("insert into till.lot (id, account, bought, size, free, made, hold, hold_why, wishes, his_wish) select id, account, true, coins, coins, @at, case when @back then 'wish' when " + Unjudged + " then 'staff' end, case when @back then 'over-limit' when " + Unjudged + " then 'odd-word' end, case when @back then 1 else 0 end, case when @back then false end from till.orders where id = @id", new { id, at, back });
    }
    /// <summary>TILL-11: from now on its room is free for others, so it lies in the journal: a restore that forgot it would count an order that comes in late beside those that took its room.</summary>
    static async Task GiveUp(Tx t, Order o) { var e = new FailedEntry(o.Id.ToString()); await t.Journal("failed", e); await SetFailed(t, e); }
    static Task SetFailed(Tx t, FailedEntry e) => t.Do("update till.orders set state = 'failed', ask_at = null where id = @id and state = 'asked'", new { id = long.Parse(e.Order) });
    public static Task Strange(Tx t, string order, string said) =>
        t.Do("insert into till.strange (order_no, said, at) values (@order, @said, @Now) on conflict do nothing", new { order = order.Length > 40 ? order[..40] : order, said, t.Now });

    // ---------------------------------------------------------------- giving back

    /// <summary>TILL-7: the lot is frozen and the wish written, here and in the journal; only then the shop is called. Nothing is given back on any other road.</summary>
    public async Task Wish(Tx t, long id, Guid? account, string? by, Guid? request = null, string[]? ends = null)
    {
        if (await Held(t, id) is not { } o || account is { } a && a != o.Account) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (request is { } r && await t.Did(r, "hold", "order", id.ToString()) || o.State == "back") return;       // sent late once more: it does not wish again after a no
        if (await LotOf(t, id) is not { } l) throw new Refuse(Refusals.NotPaid, 409);
        if (l.Hold == "wish" && by == null) return;
        if (l.Hold != null && by == null) throw new Refuse(Refusals.Frozen, 409);
        if (by == null && (l.Denied || o.Made < t.Now.AddDays(-set.WishDays))) throw new Refuse(Refusals.TooLate, 409);
        // TILL-25: he said yes to a list. From here on nothing new can hang on this lot, so what ends is this list, or less if something of it ends by itself
        if (ends != null && !(await Hangs(t, id)).Order(StringComparer.Ordinal).SequenceEqual(ends.Order(StringComparer.Ordinal))) throw new Refuse(Refusals.LookAgain, 409);
        var e = new HoldEntry(id.ToString(), "wish", null, o.PartCents, by, Ends: ends); await t.Journal("hold", e, request); await SetHold(t, e, t.Now);
        await t.Do("update till.orders set ask_at = @at, asks = 0 where id = @id", new { id, at = by == null ? t.Now.AddSeconds(set.ShopSeconds * 4) : t.Now });       // his own request calls the shop at once; the queue only if that dies
    }
    static Task<List<string>> Hangs(Tx t, long lot) => t.Many<string>("select s.id::text from till.part p join till.spending s on s.id = p.spending where p.lot = @lot and s.ended is null", new { lot });
    static async Task SetHold(Tx t, HoldEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        await t.Do("update till.lot set wishes = wishes + case when @Hold = 'wish' and (hold is distinct from 'wish' or @By::text is not null) then 1 else 0 end, his_wish = @Hold = 'wish' and case when hold = 'wish' then his_wish else @By::text is null end, hold = @Hold, hold_why = @Why, denied = denied or @Denied where id = @id and not gone", new { id, e.Hold, e.Why, e.Denied, e.By });
        await t.Do("update till.orders set part_cents = greatest(part_cents, @PartCents), ask_at = case when @Hold = 'wish' then ask_at end, back_why = coalesce(@Said, back_why) where id = @id", new { id, e.PartCents, e.Hold, e.Said }); await OutOfOpen(t, id, at, his: e.Hold == "wish" && e.By == null);
    }
    /// <summary>The shop said no for good: the coins are free again, and he cannot wish it a second time. If a part went back before, a person looks at it again.</summary>
    /// <param name="wish">Which wish it is an answer to: a late one ends no newer wish.</param>
    public async Task Deny(Tx t, long id, int wish)
    {
        if (await Held(t, id) is not { } o || await LotOf(t, id) is not { Hold: "wish" } || await t.One<int>("select wishes from till.lot where id = @id", new { id }) != wish) return;
        // one line, not two: half of it would free coins whose money is partly gone
        if (o.PartCents > 0 || (await Doubts(t, id)).Count > 0) { var h = new HoldEntry(id.ToString(), "staff", o.PartCents > 0 ? "part-refund" : "odd-word", o.PartCents, null, true); await t.Journal("hold", h); await SetHold(t, h, t.Now); }
        else { var e = new FreeEntry(id.ToString(), true, null); await t.Journal("free", e); await SetFree(t, e); }
    }
    static async Task SetFree(Tx t, FreeEntry e)
    {
        var id = long.Parse(e.Order);
        await t.Do("update till.lot set hold = null, hold_why = null, denied = denied or @Denied where id = @id and not gone", new { id, e.Denied }); await Quiet(t, id);
        if (e.By != null) await t.Do("update till.doubt set judged = true where order_id = @id", new { id });
    }

    /// <summary>TILL-5, 10: the money went back at the shop. Too many of these in one hour, and a person looks first: the lot stays frozen until he says so, however long that takes.</summary>
    async Task Back(Tx t, Order o, string? why, ShopOrder said)
    {
        if (o.State == "back") return;
        var lot = await LotOf(t, o.Id); var how = lot?.Hold == "wish" ? "wish" : "shop";
        if (lot is { Gone: false } && how == "shop")
        {
            await t.Do("select one from till.sales for update");           // counted one after the other
            if (await t.One<bool>("select (let_until is null or let_until <= @Now) and (@waits or (select count(*) from till.orders where back_how = 'shop' and back_at > @from) >= @MostBacks) from till.sales", new { waits = lot.HoldWhy == "many-backs", t.Now, from = t.Now.AddHours(-1), set.MostBacks }))
            {
                if (lot.HoldWhy != "many-backs") { var h = new HoldEntry(o.Id.ToString(), "staff", "many-backs", o.PartCents, null, Said: why); await t.Journal("hold", h); await SetHold(t, h, t.Now); }
                return;
            }
        }
        var e = new BackEntry(o.Id.ToString(), how, why, TaxOf(o, said), When(said)); await t.Journal("back", e); await SetBack(t, e, t.Now);
    }
    /// <summary>The rest of the lot goes; what it helped to buy ends; other lots get back what they had paid towards it.</summary>
    static async Task SetBack(Tx t, BackEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        if (await t.Do("update till.orders set state = 'back', ask_at = null, back_at = @at, back_how = @How, back_why = coalesce(@Why, back_why), tax = coalesce(tax, @Tax), charged_at = coalesce(charged_at, @Charged) where id = @id and state <> 'back'", new { id, at, e.How, e.Why, e.Tax, e.Charged }) != 1) return;
        var hit = await t.Many<Guid>("select s.id from till.spending s join till.part p on p.spending = s.id where p.lot = @id and s.ended is null", new { id });
        var worn = await t.Many<Guid>("select id from till.spending where id = any(@hit) and not held", new { hit = hit.ToArray() });       // what is only held is worn nowhere
        var others = await EndFor(t, [.. hit], at);
        await t.Do("update till.lot l set free = l.free + x.coins from (select lot, sum(coins)::bigint as coins from till.part where spending = any(@hit) group by lot) x where l.id = x.lot and l.id <> @id and not l.gone", new { hit = hit.ToArray(), id });
        await t.Do("update till.spending set ended = @at, held = false where id = any(@hit)", new { hit = hit.ToArray(), at });
        // whose wish it is says the first line after the last wish that ended
        await t.Do("""
            update till.lot set his_wish = hold_why is distinct from 'over-limit' and coalesce((select body->>'by' is null from till.journal where kind = 'hold' and body->>'order' = @Order and body->>'hold' = 'wish'
              and no > coalesce((select max(no) from till.journal where body->>'order' = @Order and (kind = 'free' or kind = 'hold' and body->>'hold' <> 'wish')), 0) order by no limit 1), false) where id = @id and hold = 'wish' and his_wish is null
            """, new { id, e.Order });
        if (await t.One<(Guid Account, long Size)?>("select account, size from till.lot where id = @id and not gone and not (hold is not distinct from 'wish' and his_wish)", new { id }) is { } news)
            await Waits(t, news.Account, "back", e.Order, news.Size, [.. await t.Many<string>("select sku from till.spending where id = any(@worn) order by made, id", new { worn = worn.ToArray() })], at);
        await t.Do("update till.lot set free = 0, gone = true, hold = null, hold_why = null where id = @id", new { id });
        var whose = await t.One<Guid>("select account from till.orders where id = @id", new { id }); var lost = await MaybeWorn(t, id);
        if (worn.Count > 0 || lost) await Taken(t, whose); if (lost) others = [.. others.Union(await MaybeWhole(t, whose))];
        foreach (var other in others) await Taken(t, other);
    }
}
