using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-16: any whole number of coins, the price from our table in the currency the shop names for him, kept by the order for ever.</summary>
public sealed class TillPrice
{
    static Task<WaresAnswer> Wares(Shopping t, Guid who) => Task.Run(async () => (await t.Send<WaresAnswer>("/v1/purse/wares", null, who)).Ok);
    /// <summary>In Germany one coin is one cent. In Japan two coins are 300, and the shop takes only whole hundreds there: so an odd number of coins has no price, and nothing is rounded.</summary>
    [Fact] public async Task AnyAmount()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); Assert.Equal(new Price("EUR", 1, 1, 100, 10_000), (await Wares(t, kim)).Price);
        foreach (var coins in new[] { 100L, 137, 10_000 }) await t.Bought(kim, coins, coins); Assert.Equal(10_237, (await t.Purse(kim)).Coins);
        foreach (var coins in new[] { 0, -5, 99, 10_001, long.MaxValue, long.MinValue }) Say.Is(Refusals.AmountNotAllowed, await t.Buy(kim, coins, coins));
        foreach (var cents in new[] { 499, 501, 0, -500, long.MaxValue }) Say.Is(Refusals.PriceChanged, await t.Buy(kim, 500, cents)); Say.Is(Refusals.PriceChanged, await t.Buy(kim, currency: "USD"));
        var yui = Guid.NewGuid(); await t.Buyer(yui, "JP", "JPY"); Assert.Equal(new Price("JPY", 2, 300, 100, 10_000), (await Wares(t, yui)).Price);
        var id = await t.Bought(yui, 138, 20_700, "JPY"); Say.Is(Refusals.AmountNotAllowed, await t.Buy(yui, 137, 20_550, currency: "JPY")); Say.Is(Refusals.PriceChanged, await t.Buy(yui, 138, 138, currency: "JPY")); Say.Is(Refusals.PriceChanged, await t.Buy(yui, 138, 20_700));
        var x = Assert.Single((await t.Purse(yui)).Orders); Assert.Equal((138L, 20_700L, "JPY"), (x.Coins, x.Cents, x.Currency));
        Assert.Equal("JP JPY 1 1881", await o.Stack.Ask<string>($"select country || ' ' || currency || ' ' || price_no || ' ' || tax from till.orders where id = {id}")); await TillShared.Sound(t);
        await Assert.ThrowsAnyAsync<Exception>(() => o.Stack.Sql("insert into till.price (no, currency, coins, amount, unit) values (2, 'JPY', 2, 350, 100)"));     // the shop would not take it
    }
    /// <summary>An order is open when the prices double. It is charged as he saw it. A restore forgets neither its price nor that a newer table was in force: without that table nothing is sold.</summary>
    [Fact] public async Task OldOrderKeepsItsPrice()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        const string Table = "insert into till.price (no, currency, coins, amount) values (2, 'EUR', 1, 2)"; var r = Guid.NewGuid(); var old = (await t.Buy(kim, request: r)).Ok.Order; await t.Agree(old); await s.Sql(Table);
        Assert.Equal(new Price("EUR", 1, 2, 100, 10_000), (await Wares(t, kim)).Price); Say.Is(Refusals.PriceChanged, await t.Buy(kim)); Assert.Equal(old, (await t.Buy(kim, request: r)).Ok.Order); Say.Is(Refusals.BadRequest, await t.Buy(kim, 500, 1000, r));
        Assert.Equal("paid", (await t.Finish(kim, old)).Ok.State); await t.Bought(lee, 500, 1000); const string All = "select string_agg(coins || ' ' || cents || ' ' || country || ' ' || currency || ' ' || price_no || ' ' || tax || ' ' || state || ' ' || charged_at, ', ' order by cents) from till.orders";
        var was = await s.Ask<string>(All); Assert.StartsWith("500 500 DE EUR 1 79 paid", was); Assert.Contains("500 1000 DE EUR 2 159 paid", was);
        s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); if (till) Assert.Contains("price table is missing", said); }
        Assert.Equal(was, await s.Ask<string>(All)); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        Say.Is(Refusals.NoPriceHere, await t.Buy(kim)); Assert.Null((await t.State()).Prices); await s.Sql(Table); Assert.Equal(2, (await t.State()).Prices); await t.Bought(kim, 500, 1000); await TillShared.Sound(t);
    }
    /// <summary>No price, no guess: not from an older table, not when the shop does not say who he is. The things can be looked at all the same.</summary>
    [Fact] public async Task UnknownCurrency()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid();
        async Task None(string why, string currency) { var w = await Wares(t, kim); Assert.Null(w.Price); Assert.Equal(why, w.NoPrice); Assert.NotEmpty(w.Things); Say.Is(why, await t.Buy(kim, currency: currency)); }
        await t.Buyer(kim, "CH", "CHF"); await None(Refusals.NoPriceHere, "CHF"); await None(Refusals.NoPriceHere, "EUR");
        await t.Buyer(kim, locked: true); await None(Refusals.BuyerLocked, "EUR"); foreach (var (country, currency) in new[] { ("DE", ""), ("", "EUR"), ("DE", "euro"), ("de", "EUR") }) { await t.Buyer(kim, country, currency); await None(Refusals.ShopAway, "EUR"); }
        await t.Buyer(kim); await t.Mood(new { down = 1.0, only = "buyer" }); await None(Refusals.ShopAway, "EUR"); await t.Mood(new { }); await t.Bought(kim);
        await o.Stack.Sql("insert into till.price (no, currency, coins, amount) values (2, 'USD', 1, 1)"); await None(Refusals.NoPriceHere, "EUR"); Assert.Equal(500, (await t.Purse(kim)).Coins); Assert.Single(await t.Sales()); await TillShared.Sound(t);
    }
    /// <summary>The right number in another currency, more tax than price, or a tax that changes later: nothing is booked by it and nothing freed, and staff read it.</summary>
    [Fact] public async Task ShopMustMeanTheSameMoney()
    {
        await using var o = await OwnTill.Make(); var t = o.T;
        foreach (var how in new Func<Shopping.Sale, Shopping.Sale>[] { s => s with { Currency = "USD" }, s => s with { Tax = 501 }, s => s with { Tax = -1 } })
        {
            var kim = Guid.NewGuid(); var id = (await t.Buy(kim)).Ok.Order; var good = (await t.Sales()).Single(x => x.Order == id) with { State = "charged" }; await t.Lie(how(good)); Assert.Equal("failed", (await t.Finish(kim, id)).Ok.State); Assert.Equal(0, (await t.Purse(kim)).Coins);
            Assert.Contains((await t.State()).Strange, x => x.Order == id); await t.Lie(good); await TillShared.Until(async () => (await t.Purse(kim)).Coins == 500, "the right word counts");
        }
        var lee = Guid.NewGuid(); var o2 = await t.Bought(lee); var was = (await t.Sales()).Single(x => x.Order == o2); await t.Lie(was with { State = "back", BackCents = 500, Tax = was.Tax + 1 });
        await TillShared.Until(async () => (await t.Purse(lee)).Frozen == 500, "frozen, not booked"); Assert.Equal([$"back 500 500 tax {was.Tax + 1}"], (await t.State()).Held.Single(h => h.Order == o2).Doubts); Assert.Equal("paid", (await t.Purse(lee)).Orders.Single().State); await TillShared.Sound(t);
    }
}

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
        var kim = Guid.NewGuid(); await t.Bought(kim); var two = await t.Bought(kim); var three = await t.Bought(kim); await t.Bank(two, why: "support"); await t.Bank(three, 100, "support");
        var early = (await t.Buy(kim)).Ok.Order; await t.Agree(early); await t.Lie((await t.Sales()).Single(x => x.Order == early) with { State = "back", BackCents = 500, Why = "support" });         // we first hear of this one when all is over
        var want = Same("DE", "EUR", 2000, 4 * 79, 1100); async Task<bool> So() => (await Of(t, month)) is [var x] && x with { Which = want.Which } == want && x.Which.Length == 0;
        await TillShared.Until(So, "both say the same"); s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); }
        foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); await TillShared.Until(So, "and after a restore");
        await t.Lie(new("4711", "", "", "charged", 700, 0, 0, true, default, Tax: 111)); await TillShared.Until(async () => (await Of(t, month)).Single().ShopCharged == 2700, "the shop's side has it");
        var row = (await Of(t, month)).Single(); Assert.Equal((2000L, 316L, 427L), (row.Charged, row.Tax, row.ShopTax)); Assert.Equal(["4711"], row.Which); Say.Yes(await t.Buy(kim)); Assert.Empty(await Of(t, "2020-01"));
        foreach (var bad in new[] { "", "2026", "2026-13", "2026-1", "0001-01", "9999-12" }) Say.Is(Refusals.BadRequest, await t.Send<SumsAnswer>("/staff/till/sums", new SumsAsk(bad))); await TillShared.Sound(t);
    }
    /// <summary>A word we do not know says nothing about the month in which it was charged; a word that says there was no money takes it out.</summary>
    [Fact] public async Task UnknownWordStaysInItsMonth()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); async Task<bool> Shop(long cents) => (await Of(t, Now)) is [var x] && x.Charged == 500 && x.ShopCharged == cents; await TillShared.Until(() => Shop(500), "both say the same");
        var sale = (await t.Sales()).Single(x => x.Order == id) with { Charged = null }; await t.Lie(sale with { State = "disputed" }); await TillShared.Until(async () => (await t.State()).Strange.Any(x => x.Order == id), "staff see the word"); Assert.True(await Shop(500));
        await t.Lie(sale with { State = "none" }); await TillShared.Until(() => Shop(0), "the shop knows of no money");
    }
    /// <summary>Two currencies in one country and one currency in two countries are three rows. Numbers as large as they go stop at the largest and break nothing.</summary>
    [Fact] public async Task CurrenciesStayApart()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var month = Now; var (kim, lee, ann) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()); await t.Buyer(lee, "DE", "USD"); await t.Buyer(ann, "US", "USD");
        await t.Bought(kim); await t.Bought(lee, currency: "USD"); await t.Bought(ann, currency: "USD"); var want = new[] { Same("DE", "EUR", 500, 79, 0), Same("DE", "USD", 500, 79, 0), Same("US", "USD", 500, 0, 0) };
        await TillShared.Until(async () => (await Of(t, month)) is { Length: 3 } r && r.Zip(want).All(x => x.First.Which.Length == 0 && x.First with { Which = x.Second.Which } == x.Second), "three rows, both sides the same");
        foreach (var n in new[] { "1", "2" }) await t.Lie(new(n, "", "", "charged", long.MaxValue, 0, 0, true, default, Country: "US", Currency: "USD")); await TillShared.Until(async () => (await Of(t, month))[2].ShopCharged == long.MaxValue, "the largest"); Assert.Equal(500, (await Of(t, month))[2].Charged); await TillShared.Sound(t);
    }
}

/// <summary>TILL-24: selling shut for one way or one country. Giving back is never shut by it.</summary>
public sealed class TillShut
{
    static readonly HttpClient Web = new();
    static ShutAsk Ask(string what, string name, bool shut = true) => new(Guid.NewGuid().ToString(), what, name, shut, "tester", "the law there");
    static Task<Said<Yes>> Send(Shopping t, ShutAsk a) => t.Send<Yes>("/staff/till/shut", a);
    /// <summary>Germany is shut while an order there is open: no new one, and the open one is not charged. America buys on. A restore opens nothing.</summary>
    [Fact] public async Task OneCountryOnly()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var (kim, ann) = (Guid.NewGuid(), Guid.NewGuid()); await t.Buyer(ann, "US", "USD"); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); await t.Buyer(ann, "US", "USD");
        var open = (await t.Buy(kim)).Ok.Order; await t.Agree(open); var shut = Ask("country", "DE"); Say.Yes(await Send(t, shut)); Say.Yes(await Send(t, shut)); Say.Is(Refusals.BadRequest, await Send(t, shut with { Shut = false })); Say.Is(Refusals.BadRequest, await Send(t, shut with { Name = "US" }));
        // a question that forgets to say open or shut decides nothing
        async Task<int> Raw(string path, string body) { using var q = new HttpRequestMessage(HttpMethod.Post, s.StaffAddress("till-a") + path) { Content = new StringContent(body, null, "application/json") }; q.Headers.TryAddWithoutValidation("Authorization", "Staff " + s.TillKey("staff")); using var r = await Web.SendAsync(q); return (int)r.StatusCode; }
        Assert.Equal(400, await Raw("/staff/till/shut", $$"""{"request":"{{Guid.NewGuid()}}","what":"country","name":"DE","by":"tester","reason":"none"}""")); Assert.Equal(400, await Raw("/staff/till/sales", $$"""{"request":"{{Guid.NewGuid()}}","by":"tester"}"""));
        async Task Shut() { Say.Is(Refusals.ClosedHere, await t.Buy(kim)); Say.Is(Refusals.ClosedHere, await t.Finish(kim, open)); Assert.Equal("begun", (await t.Sales()).Single(x => x.Order == open).State); var w = (await t.Send<WaresAnswer>("/v1/purse/wares", null, kim)).Ok; Assert.Equal((null, Refusals.ClosedHere), (w.Price, w.NoPrice)); }
        await Shut(); await t.Bought(ann, currency: "USD"); Assert.Equal(("country", "DE", "tester", "the law there"), (await t.State()).Shut!.Select(x => (x.What, x.Name, x.By, x.Reason)).Single());
        s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); await Shut();
        Say.Yes(await Send(t, Ask("country", "DE", false))); Assert.Empty((await t.State()).Shut!); Assert.Equal("paid", (await t.Finish(kim, open)).Ok.State);
        foreach (var (what, name) in new[] { ("country", "de"), ("country", "Germany"), ("way", "DE"), ("age", "18"), ("way", "hats") }) Say.Is(Refusals.BadRequest, await Send(t, Ask(what, name))); await TillShared.Sound(t);
    }
    /// <summary>The selling of coins is shut everywhere. What he has he may spend and give back, and what was charged before counts.</summary>
    [Fact] public async Task GivingBackStaysOpen()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var one = await t.Bought(kim); await t.Bought(kim); var late = (await t.Buy(kim)).Ok.Order; await t.Lie((await t.Sales()).Single(x => x.Order == late) with { State = "charged" }); Say.Yes(await Send(t, Ask("way", "coins"))); Say.Yes(await Send(t, Ask("country", "DE")));
        Say.Is(Refusals.ClosedHere, await t.Buy(kim)); Assert.Equal("paid", (await t.Finish(kim, late)).Ok.State); Say.Yes(await t.Spend(kim)); Assert.Equal("back", (await t.GiveBack(kim, one)).Ok.State); Assert.Equal(1000, (await t.Purse(kim)).Coins);
        Say.Yes(await Send(t, Ask("country", "DE", false))); Say.Is(Refusals.ClosedHere, await t.Buy(kim)); Say.Yes(await Send(t, Ask("way", "coins", false))); Say.Yes(await t.Buy(kim)); await TillShared.Sound(t);        // each by itself
    }
}
