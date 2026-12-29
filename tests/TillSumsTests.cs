using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-19: our sums beside those of the shop's report.</summary>
public sealed class TillSums
{
    static string Month(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM"); static string Now => Month(DateTimeOffset.UtcNow);
    static async Task<SumRow[]> Of(Shopping t, string month) => (await t.Send<SumsAnswer>("/staff/till/sums", new SumsAsk(month))).Ok.Rows;
    static SumRow Same(string country, string currency, long charged, long tax, long back) => new(country, currency, charged, tax, back, charged, tax, back, []);
    /// <summary>One order stays, one goes back, of one a part. Both sides say the same, also after a restore from the journal. Then the shop reports money for an order we do not have: both numbers are shown, and the sales go on.</summary>
    [Fact] public async Task EqualTheReport()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var month = Now; s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var kim = Guid.NewGuid(); await t.Ordered(kim); var two = await t.Ordered(kim); var three = await t.Ordered(kim); await t.Bank(two, why: "support"); await t.Bank(three, 100, "support");
        var early = (await t.Order(kim)).Ok.Order; await t.Agree(early); await t.Lie((await t.Sales()).Single(x => x.Order == early) with { State = "back", BackCents = 500, Why = "support" });         // we first hear of this one when all is over
        var want = Same("DE", "EUR", 2000, 4 * 79, 1100); async Task<bool> So() => (await Of(t, month)) is [var x] && x with { Which = want.Which } == want && x.Which.Length == 0;
        await TillShared.Until(So, "both say the same"); s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); }
        foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); await TillShared.Until(So, "and after a restore");
        await t.Lie(new("4711", "", "", "charged", 700, 0, 0, true, default, Tax: 111)); await TillShared.Until(async () => (await Of(t, month)).Single().ShopCharged == 2700, "the shop's side has it");
        var row = (await Of(t, month)).Single(); Assert.Equal((2000L, 316L, 427L), (row.Charged, row.Tax, row.ShopTax)); Assert.Equal(["4711"], row.Which); Say.Yes(await t.Order(kim)); Assert.Empty(await Of(t, "2020-01"));
        foreach (var bad in new[] { "", "2026", "2026-13", "2026-1", "0001-01", "9999-12" }) Say.Is(Refusals.BadRequest, await t.Send<SumsAnswer>("/staff/till/sums", new SumsAsk(bad))); await TillShared.Sound(t);
    }
    /// <summary>An order from a pack, and one from before we kept country and time: what it does not know comes from the report.</summary>
    [Fact] public async Task OldOrders()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); await t.Bought(kim); var old = await t.Bought(kim); await o.Stack.Sql($"update till.orders set country = null, charged_at = null where id = {old}");
        await TillShared.Until(async () => (await Of(t, Now)) is [{ Charged: 998, ShopCharged: 998, Country: "DE", Currency: "EUR", Which.Length: 0 } x] && x.Tax == x.ShopTax, "both say the same"); await TillShared.Sound(t);
        // the program before this one had read the report to its end and noted no line: the first reading goes back to our first order
        o.Stack.KillAll(); await o.Stack.Sql("delete from till.said; update till.sales set noted = false, report_to = now() + interval '8 days'"); foreach (var l in await o.Stack.StartAll()) Assert.StartsWith("READY", l);
        await TillShared.Until(async () => (await Of(t, Now)) is [{ Charged: 998, ShopCharged: 998, Which.Length: 0 }], "the old lines are there");
    }
    /// <summary>What a person let go long ago comes by once more in the first reading. It locks nobody a second time.</summary>
    [Fact] public async Task OldPartLocksNobody()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var old = await t.Bought(kim); await t.Bank(old, 100); await TillShared.Until(async () => await o.Stack.Ask<long>("select count(*) from till.locked") == 1, "it locks");
        o.Stack.KillAll(); await o.Stack.Sql("delete from till.locked; delete from till.said; update till.sales set noted = false, report_to = now() + interval '8 days'"); foreach (var l in await o.Stack.StartAll()) Assert.StartsWith("READY", l);
        await TillShared.Until(async () => await o.Stack.Ask<bool>("select noted from till.sales"), "the old lines are read"); await TillShared.Ready(t); Assert.Equal(1, await o.Stack.Ask<long>("select count(*) from till.said")); Say.Yes(await t.Buy(kim));
    }
    /// <summary>An odd word that a person has judged hides no payback that the program before this one missed.</summary>
    [Fact] public async Task OldBackIsHeard()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var old = await t.Bought(kim); await o.Stack.Sql($"insert into till.doubt (order_id, word, judged) values ({old}, 'moon 499 0', true)");
        await t.Mood(new { reportLate = 600_000 }); await t.Bank(old, why: "support"); o.Stack.KillAll(); await o.Stack.Sql("delete from till.said; update till.sales set noted = false, report_to = now() + interval '8 days'");
        foreach (var l in await o.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "it is heard");
    }
    /// <summary>A country the shop does not name is that of our order.</summary>
    [Fact] public async Task CountryNotNamed()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Ordered(kim); await t.Lie((await t.Sales()).Single(x => x.Order == id) with { Country = null });
        await TillShared.Until(() => o.Stack.Ask<bool>($"select country = '' from till.said where order_no = '{id}'"), "the line without a country"); var row = Assert.Single(await Of(t, Now)); Assert.Equal(("DE", 500L, 500L), (row.Country, row.Charged, row.ShopCharged));
    }
    /// <summary>A word we do not know says nothing about the month in which it was charged; a word that says there was no money takes it out.</summary>
    [Fact] public async Task UnknownWordStaysInItsMonth()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Ordered(kim); async Task<bool> Shop(long cents) => (await Of(t, Now)) is [var x] && x.Charged == 500 && x.ShopCharged == cents; await TillShared.Until(() => Shop(500), "both say the same");
        var sale = (await t.Sales()).Single(x => x.Order == id) with { Charged = null }; await t.Lie(sale with { State = "disputed" }); await TillShared.Until(async () => (await t.State()).Strange.Any(x => x.Order == id), "staff see the word"); Assert.True(await Shop(500));
        await o.Stack.Sql("delete from till.said"); await t.Lie(sale with { State = "argued" }); await TillShared.Until(() => Shop(500), "a line we never had: our order knows when it was charged");
        await t.Lie(sale with { State = "none" }); await TillShared.Until(() => Shop(0), "the shop knows of no money");
    }
    /// <summary>Two currencies in one country and one currency in two countries are three rows. Numbers as large as they go stop at the largest and break nothing.</summary>
    [Fact] public async Task CurrenciesStayApart()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var month = Now; var (kim, lee, ann) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()); await t.Buyer(lee, "DE", "USD"); await t.Buyer(ann, "US", "USD");
        await t.Ordered(kim); await t.Ordered(lee, currency: "USD"); await t.Ordered(ann, currency: "USD"); var want = new[] { Same("DE", "EUR", 500, 79, 0), Same("DE", "USD", 500, 79, 0), Same("US", "USD", 500, 0, 0) };
        await TillShared.Until(async () => (await Of(t, month)) is { Length: 3 } r && r.Zip(want).All(x => x.First.Which.Length == 0 && x.First with { Which = x.Second.Which } == x.Second), "three rows, both sides the same");
        foreach (var n in new[] { "1", "2" }) await t.Lie(new(n, "", "", "charged", long.MaxValue, 0, 0, true, default, Country: "US", Currency: "USD")); await TillShared.Until(async () => (await Of(t, month))[2].ShopCharged == long.MaxValue, "the largest"); Assert.Equal(500, (await Of(t, month))[2].Charged); await TillShared.Sound(t);
    }
}
