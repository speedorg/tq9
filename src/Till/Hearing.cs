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
        said = Clean(said);
        if (!long.TryParse(said.Order, out var id) || await Held(t, id) is not { } o) { await Strange(t, said.Order, $"{said.State} {said.Cents}: an order we do not know"); return false; }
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
                await Paid(t, o, said); await Because(t, o, said.Why);
                if (said.BackCents > o.PartCents && await LotOf(t, id) is { Gone: false } l)
                {
                    // a wish goes on, and money that went back whole stays frozen for that: only the sum is noted
                    var stays = l.Hold == "wish" || l.HoldWhy == "many-backs";
                    var h = new HoldEntry(said.Order, stays ? l.Hold! : "staff", stays ? l.HoldWhy : "part-refund", said.BackCents, null); await t.Journal("hold", h); await SetHold(t, h, t.Now);
                }
                break;
            case "back": var why = await Because(t, o, said.Why); await Back(t, o, why, said); return true;
            case not ("none" or "begun" or "failed") when o.State == "paid": return await Odd(t, o, said);
            default: if (o.State == "asked" && o.Made < t.Now.AddDays(-1)) await GiveUp(t, o); await Strange(t, said.Order, "a word we do not know: " + said.State); return false;
        }
        await Quiet(t, id); return true;
    }
    /// <summary>TILL-11: from now on its room is free for others, so it lies in the journal: a restore that forgot it would count an order that comes in late beside those that took its room.</summary>
    static async Task GiveUp(Tx t, Order o) { var e = new FailedEntry(o.Id.ToString()); await t.Journal("failed", e); await SetFailed(t, e); }
    static Task SetFailed(Tx t, FailedEntry e) => t.Do("update till.orders set state = 'failed', ask_at = null where id = @id and state = 'asked'", new { id = long.Parse(e.Order) });
    /// <summary>TILL-16: his price, in the currency of the order, of which the tax is a part that never changes.</summary>
    static bool SameMoney(Order o, ShopOrder said) => said.Cents == o.Cents && said.Currency == o.Currency && GoodTax(o, said);
    static bool GoodTax(Order o, ShopOrder said) => said.Tax >= 0 && said.Tax <= said.Cents && (o.Tax ?? said.Tax) == said.Tax;
    static ShopOrder Clean(ShopOrder said) => said with { State = said.State.Length > 40 ? said.State[..40] : said.State, Why = Plain(said.Why), Currency = Plain(said.Currency) ?? "", Country = Plain(said.Country) ?? "" };
    /// <summary>TILL-19: the line of the report as it was said, before anybody tries to book it: also what we cannot book has to stand in the shop's sums.</summary>
    public static async Task Note(Tx t, ShopOrder said)
    {
        said = Clean(said); var money = said.State is "charged" or "part" or "back"; var none = said.State is "none" or "begun" or "failed";
        // a word we do not know takes no money out of the month in which it was charged
        await t.Do("""
            insert into till.said (order_no, country, currency, cents, tax, back, charged, at) values (@No, @Country, @Currency, @Cents, @Tax, @BackCents, @Charged, @At)
            on conflict (order_no) do update set country = excluded.country, currency = excluded.currency, cents = excluded.cents, tax = excluded.tax, back = excluded.back, charged = case when @none then null else coalesce(excluded.charged, said.charged) end, at = excluded.at
              where excluded.at >= said.at or said.at > @Now
            """, new { No = Plain(said.Order), said.Country, said.Currency, said.Cents, said.Tax, said.BackCents, Charged = none ? null : said.Charged ?? (money ? said.At : (DateTimeOffset?)null), said.At, none, t.Now });
    }
    /// <summary>TILL-17: why it went back. Bank, fraud and a word we do not know lock his buying, before and apart from the booking, which the flood of TILL-10 may hold up. The same word again never locks twice: a person has judged it.</summary>
    static async Task<string?> Because(Tx t, Order o, string? said)
    {
        // that he wished it too says nothing: the bank may have been faster
        if (said == null && o.State == "back") return null; var why = said ?? "not said";
        if (why is "asked" or "support" || await t.One<bool>("select exists (select from till.locked where order_id = @Id and why = @why)", new { o.Id, why })) return why;
        var e = new LockEntry(o.Id.ToString(), why); await t.Journal("lock", e); await SetLock(t, e, t.Now); return why;
    }
    /// <summary>What the database cannot keep (a zero, half a letter) would leave the whole payback unbooked.</summary>
    static string? Plain(string? word) => word == null ? null : string.Concat(word.Take(40).Select(c => char.IsControl(c) || char.IsSurrogate(c) ? '?' : c));
    static async Task SetLock(Tx t, LockEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order); await t.Do("insert into till.locked (order_id, why, at) values (@id, @Why, @at) on conflict do nothing", new { id, e.Why, at });
        await t.Do("update till.orders set back_why = @Why where id = @id", new { id, e.Why });
    }
    static Task<bool> Locked(Tx t, Guid account) => t.One<bool>("select exists (select from till.locked l join till.orders o on o.id = l.order_id where o.account = @account and not l.judged)", new { account });
    /// <summary>Does this order's owner have to wait for a person?</summary>
    public static Task<bool> LockedFor(Tx t, long id) => t.One<bool>("select exists (select from till.locked l join till.orders o on o.id = l.order_id where o.account = (select account from till.orders where id = @id) and not l.judged)", new { id });
    /// <summary>A person has looked at this order and lets its owner buy again.</summary>
    /// <param name="why">The words he saw. Another one by now = look again.</param>
    public async Task Unlock(Tx t, long id, string[] why, string by, Guid request)
    {
        if (await Held(t, id) == null) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (await t.Did(request, "unlock", "order", id.ToString())) return;
        if (!(await t.Many<string>("select why from till.locked where order_id = @id and not judged", new { id })).ToHashSet().SetEquals(why)) throw new Refuse(Refusals.AmountChanged, 409);
        var e = new UnlockEntry(id.ToString(), why, by); await t.Journal("unlock", e, request); await SetUnlock(t, e);
    }
    static Task SetUnlock(Tx t, UnlockEntry e) => t.Do("update till.locked set judged = true where order_id = @id and why = any(@Why)", new { id = long.Parse(e.Order), e.Why });

    /// <summary>TILL-4: a word that cannot belong to our order. A person reads it; nothing is booked and nothing freed. An open order ends, so it blocks nobody's limit (paid all the same? then the right word still counts).
    /// If it speaks of money that went back, the doubt stays with the order, whatever comes after, until a person has judged this very word. The sum itself is not kept as if it were true.</summary>
    static async Task<bool> Odd(Tx t, Order o, ShopOrder said)
    {
        await Strange(t, said.Order, $"{said.State}: {said.Cents} cents, {said.BackCents} of them back, {said.Tax} tax, {said.Currency}. Our order is {o.Cents} {o.Currency}");
        if (o.State == "asked") await GiveUp(t, o); await Quiet(t, o.Id);
        var e = new DoubtEntry(said.Order, $"{said.State} {said.Cents} {said.BackCents}" + (said.Currency == o.Currency ? "" : " " + said.Currency) + (GoodTax(o, said) ? "" : " tax " + said.Tax));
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
    static Task Quiet(Tx t, long id) => t.Do("update till.orders set ask_at = null where id = @id and not exists (select from till.lot l where l.id = orders.id and l.hold = 'wish')", new { id });
    /// <summary>TILL-11: an order that we had given up left its room to others. Is there none any more when the shop has charged it all the same, it is his, but goes back at once.</summary>
    async Task Paid(Tx t, Order o, ShopOrder said)
    {
        if (o.State is "paid" or "back") return;             // heard before; "back" is the last word
        var late = o.State == "failed" && await Has(t, o.Account) + o.Coins > set.MostCoins;
        var e = new PaidEntry(o.Id.ToString(), said.Tax, said.Charged ?? said.At, late); await t.Journal("paid", e); await SetPaid(t, e, t.Now);
    }
    static async Task SetPaid(Tx t, PaidEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        if (await t.Do("update till.orders set state = 'paid', tax = @Tax, charged_at = @Charged, ask_at = case when @Back then @at else ask_at end, asks = case when @Back then 0 else asks end where id = @id and state in ('asked', 'failed')", new { id, e.Tax, e.Charged, e.Back, at }) != 1) return;
        await t.Do("insert into till.lot (id, account, bought, size, free, made, hold, hold_why, wishes) select id, account, true, coins, coins, @at, case when @Back then 'wish' when " + Unjudged + " then 'staff' end, case when @Back then 'over-limit' when " + Unjudged + " then 'odd-word' end, case when @Back then 1 else 0 end from till.orders where id = @id", new { id, at, e.Back });
    }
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
        if (account != null && !(await Hangs(t, id)).Order(StringComparer.Ordinal).SequenceEqual((ends ?? ["none"]).Order(StringComparer.Ordinal))) throw new Refuse(Refusals.LookAgain, 409);
        var e = new HoldEntry(id.ToString(), "wish", null, o.PartCents, by, Ends: account != null ? ends : null); await t.Journal("hold", e, request); await SetHold(t, e, t.Now);
        await t.Do("update till.orders set ask_at = @at, asks = 0 where id = @id", new { id, at = by == null ? t.Now.AddSeconds(set.ShopSeconds * 4) : t.Now });       // his own request calls the shop at once; the queue only if that dies
    }
    static async Task<string[]> Hangs(Tx t, long lot) => [.. await t.Many<string>("select s.id::text from till.part p join till.spending s on s.id = p.spending where p.lot = @lot and s.ended is null order by s.made, s.id", new { lot })];
    static async Task SetHold(Tx t, HoldEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        await t.Do("update till.lot set wishes = wishes + case when @Hold = 'wish' and (hold is distinct from 'wish' or @By::text is not null) then 1 else 0 end, his_wish = @Hold = 'wish' and case when hold = 'wish' then his_wish else @By::text is null end, hold = @Hold, hold_why = @Why, denied = denied or @Denied where id = @id and not gone", new { id, e.Hold, e.Why, e.Denied, e.By });
        await t.Do("update till.orders set part_cents = greatest(part_cents, @PartCents), ask_at = case when @Hold = 'wish' then ask_at end where id = @id", new { id, e.PartCents, e.Hold }); await OutOfOpen(t, id, at, his: e.Hold == "wish" && e.By == null);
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
                if (lot.HoldWhy != "many-backs") { var h = new HoldEntry(o.Id.ToString(), "staff", "many-backs", o.PartCents, null); await t.Journal("hold", h); await SetHold(t, h, t.Now); }
                return;
            }
        }
        var e = new BackEntry(o.Id.ToString(), how, said.Tax, said.Charged ?? said.At, why); await t.Journal("back", e); await SetBack(t, e, t.Now);
    }
    /// <summary>The rest of the lot goes; what it helped to buy ends; other lots get back what they had paid towards it.</summary>
    static async Task SetBack(Tx t, BackEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order);
        if (await t.Do("update till.orders set state = 'back', ask_at = null, back_at = @at, back_how = @How, back_why = coalesce(@Why, back_why), tax = coalesce(tax, @Tax), charged_at = coalesce(charged_at, @Charged) where id = @id and state <> 'back'", new { id, at, e.How, e.Why, e.Tax, e.Charged }) != 1) return;
        var hit = await t.Many<Guid>("select s.id from till.spending s join till.part p on p.spending = s.id where p.lot = @id and s.ended is null", new { id });
        var worn = await t.One<bool>("select exists (select from till.spending where id = any(@hit) and not held)", new { hit = hit.ToArray() });       // what is only held is worn nowhere
        if (await t.One<(Guid Account, long Size)?>("select account, size from till.lot where id = @id and not gone and not (hold is not distinct from 'wish' and his_wish)", new { id }) is { } news)
            await Waits(t, news.Account, "back", e.Order, news.Size, [.. await t.Many<string>("select sku from till.spending where id = any(@hit) and not held order by made, id", new { hit = hit.ToArray() })], at);
        var others = await EndFor(t, [.. hit], at);
        await t.Do("update till.lot l set free = l.free + x.coins from (select lot, sum(coins)::bigint as coins from till.part where spending = any(@hit) group by lot) x where l.id = x.lot and l.id <> @id and not l.gone", new { hit = hit.ToArray(), id });
        await t.Do("update till.spending set ended = @at, held = false where id = any(@hit)", new { hit = hit.ToArray(), at });
        await t.Do("update till.lot set free = 0, gone = true, hold = null, hold_why = null where id = @id", new { id });
        // OUT-3: the journal was lost after he had begun this order: he may have paid and bought a thing with it that only his city still knows
        var lost = await t.One<bool>("select exists (select from till.orders l, till.out o where l.id = @id and l.made <= o.lost)", new { id }); var whose = await t.One<Guid>("select account from till.orders where id = @id", new { id });
        if (worn || lost) await Taken(t, whose);
        if (lost) others = [.. others.Union(await MaybeWhole(t, whose))];
        foreach (var other in others) await Taken(t, other);
    }
    /// <summary>OUT-1, 3: something was taken from him, and the cities will hear it. The row of the counter is held until the act is over and is the last thing an act holds: so no number is seen before a lower one, and nobody waits in a circle.</summary>
    static async Task Taken(Tx t, Guid account)
    {
        var n = await t.One<long>("update till.out set last = last + 1 returning last");
        await t.Do("insert into till.change (n, account, looks, entry, at) values (@n, @account, " + LooksNumber + " + 1, @Entry, @Now)", new { n, account, t.Entry, t.Now });
    }
    /// <summary>His own count, not the common one: two cities could tell by that how much lay in between.</summary>
    internal const string LooksNumber = "(select greatest(o.first, (select max(c.looks) from till.change c where c.account = @account)) from till.out o)";
}
