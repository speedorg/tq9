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
        foreach (var coins in new[] { 100L, 137, 10_000 }) await t.Ordered(kim, coins, coins); Assert.Equal(10_237, (await t.Purse(kim)).Coins);
        foreach (var coins in new[] { 0, -5, 99, 10_001, long.MaxValue, long.MinValue }) Say.Is(Refusals.AmountNotAllowed, await t.Order(kim, coins, coins));
        foreach (var cents in new[] { 499, 501, 0, -500, long.MaxValue }) Say.Is(Refusals.PriceChanged, await t.Order(kim, 500, cents)); Say.Is(Refusals.PriceChanged, await t.Order(kim, currency: "USD"));
        var yui = Guid.NewGuid(); await t.Buyer(yui, "JP", "JPY"); Assert.Equal(new Price("JPY", 2, 300, 100, 10_000), (await Wares(t, yui)).Price);
        var id = await t.Ordered(yui, 138, 20_700, "JPY"); Say.Is(Refusals.AmountNotAllowed, await t.Order(yui, 137, 20_550, "JPY")); Say.Is(Refusals.PriceChanged, await t.Order(yui, 138, 138, "JPY")); Say.Is(Refusals.PriceChanged, await t.Order(yui, 138, 20_700));
        var x = Assert.Single((await t.Purse(yui)).Orders); Assert.Equal((138L, 20_700L, "JPY"), (x.Coins, x.Cents, x.Currency)); Say.Is(Refusals.BadRequest, await t.Send<OrderAnswer>("/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), null, 500, 500), kim));
        Assert.Equal("JP JPY 1 1881", await o.Stack.Ask<string>($"select country || ' ' || currency || ' ' || price_no || ' ' || tax from till.orders where id = {id}")); await TillShared.Sound(t);
        await Assert.ThrowsAnyAsync<Exception>(() => o.Stack.Sql("insert into till.price (no, currency, coins, amount, unit) values (2, 'JPY', 2, 350, 100)"));     // the shop would not take it
    }
    /// <summary>An order is open when the prices double. It is charged as he saw it. A restore forgets neither its price nor that a newer table was in force: without that table nothing is sold.</summary>
    [Fact] public async Task OldOrderKeepsItsPrice()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        const string Table = "insert into till.price (no, currency, coins, amount) values (2, 'EUR', 1, 2)"; var r = Guid.NewGuid(); var old = (await t.Order(kim, request: r)).Ok.Order; await t.Agree(old); await s.Sql(Table);
        Assert.Equal(new Price("EUR", 1, 2, 100, 10_000), (await Wares(t, kim)).Price); Say.Is(Refusals.PriceChanged, await t.Order(kim)); Assert.Equal(old, (await t.Order(kim, request: r)).Ok.Order); Say.Is(Refusals.BadRequest, await t.Order(kim, 500, 1000, request: r));
        Assert.Equal("paid", (await t.Finish(kim, old)).Ok.State); await t.Ordered(lee, 500, 1000); const string All = "select string_agg(coins || ' ' || cents || ' ' || country || ' ' || currency || ' ' || price_no || ' ' || tax || ' ' || state || ' ' || charged_at, ', ' order by cents) from till.orders";
        var was = await s.Ask<string>(All); Assert.StartsWith("500 500 DE EUR 1 79 paid", was); Assert.Contains("500 1000 DE EUR 2 159 paid", was);
        s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); if (till) Assert.Contains("price table is missing", said); }
        Assert.Equal(was, await s.Ask<string>(All)); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        Say.Is(Refusals.NoPriceHere, await t.Order(kim)); var now = await t.State(); Assert.Equal(((long?)null, true), (now.Prices, now.PricesMissing)); await s.Sql(Table); Assert.Equal(2, (await t.State()).Prices); await t.Ordered(kim, 500, 1000); await TillShared.Sound(t);
    }
    /// <summary>No price, no guess: not from an older table, not when the shop does not say who he is. The things can be looked at all the same.</summary>
    [Fact] public async Task UnknownCurrency()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid();
        async Task None(string why, string currency) { var w = await Wares(t, kim); Assert.Null(w.Price); Assert.Equal(why, w.NoPrice); Assert.NotEmpty(w.Things); Say.Is(why, await t.Order(kim, currency: currency)); }
        await t.Buyer(kim, "CH", "CHF"); await None(Refusals.NoPriceHere, "CHF"); await None(Refusals.NoPriceHere, "EUR");
        await t.Buyer(kim, locked: true); await None(Refusals.BuyerLocked, "EUR"); foreach (var (country, currency) in new[] { ("DE", ""), ("", "EUR"), ("DE", "euro"), ("de", "EUR") }) { await t.Buyer(kim, country, currency); await None(Refusals.ShopAway, "EUR"); }
        await t.Buyer(kim); await t.Mood(new { down = 1.0, only = "buyer" }); await None(Refusals.ShopAway, "EUR"); await t.Mood(new { }); await t.Ordered(kim);
        await o.Stack.Sql("insert into till.price (no, currency, coins, amount) values (2, 'USD', 1, 1)"); await None(Refusals.NoPriceHere, "EUR"); Assert.Equal(500, (await t.Purse(kim)).Coins); Assert.Single(await t.Sales()); await TillShared.Sound(t);
    }
    /// <summary>The right number in another currency, more tax than price, or a tax that changes later: nothing is booked by it and nothing freed, and staff read it.</summary>
    [Fact] public async Task ShopMustMeanTheSameMoney()
    {
        await using var o = await OwnTill.Make(); var t = o.T;
        foreach (var how in new Func<Shopping.Sale, Shopping.Sale>[] { s => s with { Currency = "USD" }, s => s with { Tax = 501 }, s => s with { Tax = -1 } })
        {
            var kim = Guid.NewGuid(); var id = (await t.Order(kim)).Ok.Order; var good = (await t.Sales()).Single(x => x.Order == id) with { State = "charged" }; await t.Lie(how(good)); Assert.Equal("failed", (await t.Finish(kim, id)).Ok.State); Assert.Equal(0, (await t.Purse(kim)).Coins);
            Assert.Contains((await t.State()).Strange, x => x.Order == id); await t.Lie(good); await TillShared.Until(async () => (await t.Purse(kim)).Coins == 500, "the right word counts");
        }
        var lee = Guid.NewGuid(); var o2 = await t.Ordered(lee); var was = (await t.Sales()).Single(x => x.Order == o2); await t.Lie(was with { State = "back", BackCents = 500, Tax = was.Tax + 1 });
        await TillShared.Until(async () => (await t.Purse(lee)).Frozen == 500, "frozen, not booked"); Assert.Equal([$"back 500 500 tax {was.Tax + 1}"], (await t.State()).Held.Single(h => h.Order == o2).Doubts); Assert.Equal("paid", (await t.Purse(lee)).Orders.Single().State); await TillShared.Sound(t);
    }
    /// <summary>A tax that is no number and a time that is none hide no money that went back. An order from a pack is booked, one with a price waits for a person; both lock.</summary>
    [Fact] public async Task TaxThatIsNone()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); var pack = await t.Bought(kim); var priced = await t.Ordered(lee);
        foreach (var x in (await t.Sales()).Where(x => x.Order == pack || x.Order == priced)) await t.Lie(x with { State = "back", BackCents = x.Cents, Why = "fraud", Pack = "untaxed" });
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back" && (await t.Purse(lee)).Frozen == 500, "both are heard");
        foreach (var who in new[] { kim, lee }) Say.Is(Refusals.BuyingLocked, await t.Order(who)); await TillShared.Sound(t);
    }
    /// <summary>"Charged" without the currency or the tax is no answer: the order stays open and we ask again.</summary>
    [Fact] public async Task PieceMissing()
    {
        await using var o = await OwnTill.Make(); var t = o.T;
        foreach (var how in new Func<Shopping.Sale, Shopping.Sale>[] { s => s with { Currency = null }, s => s with { Tax = null } })
        {
            var kim = Guid.NewGuid(); var id = (await t.Order(kim)).Ok.Order; var good = (await t.Sales()).Single(x => x.Order == id) with { State = "charged" };
            await t.Lie(how(good)); Assert.Equal("asked", (await t.Finish(kim, id)).Ok.State); await t.Lie(good); await TillShared.Until(async () => (await t.Purse(kim)).Coins == 500, "asked again");
        }
        await TillShared.Sound(t);
    }
    /// <summary>A line that speaks of money that went back is no charge with a piece missing: the coins freeze and he buys no more.</summary>
    [Fact] public async Task PieceMissingAndMoneyBack()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Ordered(kim);
        await t.Lie((await t.Sales()).Single(x => x.Order == id) with { State = "charged", BackCents = 100, Why = "fraud", Tax = null });
        await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "frozen"); Say.Is(Refusals.BuyingLocked, await t.Order(kim)); await TillShared.Sound(t);
    }
}
