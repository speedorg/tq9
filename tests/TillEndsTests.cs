using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-25: he sees what ends before he gives an order back, says yes to exactly that, and gets a receipt.</summary>
public sealed class TillEnds(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    async Task<PurseOrder> Row(Guid who, string order) => (await T.Purse(who)).Orders.Single(o => o.Order == order);

    [Fact] public async Task HeSeesWhatEnds()
    {
        var kim = Guid.NewGuid(); var one = await T.Bought(kim); var two = await T.Bought(kim); var open = (await T.Buy(kim)).Ok.Order;
        var coat = (await T.Spend(kim, "coat")).Ok.Id; var pin = (await T.Spend(kim, "pin")).Ok.Id;
        var first = await Row(kim, one); Assert.Equal([coat], first.Ends!); Assert.Equal(first.Made.AddDays(14), first.Until);
        Assert.Equal(new[] { coat, pin }.Order(), (await Row(kim, two)).Ends!.Order());
        var asked = await Row(kim, open); Assert.Null(asked.Until); Assert.Empty(asked.Ends!);
        await T.Bank(two, 100); await TillShared.Until(async () => (await Row(kim, two)).Hold == "staff", "it is frozen");
        Assert.Null((await Row(kim, two)).Until); Assert.NotNull((await Row(kim, one)).Until);
    }
    [Fact] public async Task NoDayWhenItIsTooLate()
    {
        await using var o = await OwnTill.Make(new() { ["WishDays"] = "1" }); var t = o.T; var kim = Guid.NewGuid();
        async Task<PurseOrder> Of(string order) => (await t.Purse(kim)).Orders.Single(x => x.Order == order);
        var late = await t.Bought(kim); await t.MoveClock(TimeSpan.FromHours(25));
        Assert.Null((await Of(late)).Until); Say.Is(Refusals.TooLate, await t.GiveBack(kim, late));
        await TillShared.Ready(t); await t.Mood(new { denies = true }); var no = await t.Bought(kim); Assert.NotNull((await Of(no)).Until);
        _ = (await t.GiveBack(kim, no)).Ok; Assert.Null((await Of(no)).Until);
    }
    [Fact] public async Task ListHasChanged()
    {
        var kim = Guid.NewGuid(); var one = await T.Bought(kim); var hat = (await T.Spend(kim)).Ok.Id; var pin = (await T.Spend(kim, "pin")).Ok.Id;
        foreach (var other in new string[][] { [], [hat], [pin], [hat, hat], [hat, pin, pin], [hat, pin, Guid.NewGuid().ToString()], [hat, "x"] })
            Say.Is(Refusals.LookAgain, await T.GiveBack(kim, one, other));
        var p = await T.Purse(kim); Assert.Equal((0L, 2), (p.Frozen, p.Things.Length)); Assert.Equal(0, (await T.Sales()).Single(x => x.Order == one).Paybacks);
        for (var i = 0; i < 2; i++) Assert.Equal("back", (await T.GiveBack(kim, one, [pin, hat])).Ok.State);
        Assert.Empty((await T.Purse(kim)).Things); await TillShared.Sound(T);
    }
    /// <summary>The same receipt however often he asks, also after a restore.</summary>
    [Fact] public async Task Receipt()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid();
        async Task Start() { foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); }
        t.Stack.KillAll(); await t.Stack.Backup(); await Start(); await TillShared.Ready(t);
        var one = await t.Bought(kim); var hat = (await t.Spend(kim)).Ok.Id;
        await t.Mood(new { never = 1.0, only = "pay-back" }); var waits = (await t.GiveBack(kim, one, [hat])).Ok; Assert.Equal(("paid", null), (waits.State, waits.Receipt));
        await t.Mood(new { }); await TillShared.Until(async () => (await t.GiveBack(kim, one, [hat])).Ok.State == "back", "it went back", 90);
        var r = (await t.GiveBack(kim, one, [hat])).Ok.Receipt!; Assert.Equal((one, 499L), (r.Order, r.Cents));
        Assert.InRange(r.At, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1)); Assert.Equal(r, (await t.Purse(kim)).Orders.Single().Receipt);
        Assert.Equal(1, await t.Stack.Ask<long>($"select count(*) from till.journal where kind = 'hold' and body::text like '%{hat}%'"));
        t.Stack.KillAll(); await t.Stack.Restore();
        foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); }
        await Start(); Assert.Equal(r, (await t.GiveBack(kim, one, [hat])).Ok.Receipt); Assert.Equal(r, (await t.Finish(kim, one)).Ok.Receipt); await TillShared.Sound(t);
    }
    /// <summary>The till first hears of the payback in his own question whether the order is paid: the receipt comes with that answer.</summary>
    [Fact] public async Task ReceiptWithTheNews()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var one = (await t.Buy(kim)).Ok.Order; await t.Mood(new { reportLate = 600 });
        await t.Lie((await t.Sales()).Single(s => s.Order == one) with { State = "back", BackCents = 499, Why = "support" });
        var said = (await t.Finish(kim, one)).Ok; Assert.Equal(("back", one), (said.State, said.Receipt?.Order)); await TillShared.Sound(t);
    }
    [Fact] public async Task LongListGoesBack()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var c = new Client(o.Stack); var kim = await o.Enter(); var who = Guid.Parse(kim.Account); var order = await t.Bought(who);
        await Parallel.ForAsync(0, 450, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (_, _) => Say.Yes(await t.Spend(who, "pin")));
        var ends = (await c.As<PurseAnswer>(kim, "/v1/purse")).Ok.Orders.Single().Ends!; Assert.Equal(450, ends.Length);
        Assert.Equal("back", (await c.As<OrderAnswer>(kim, "/v1/purse/give-back", new GiveBackAsk(order, ends))).Ok.State);
        var p = (await c.As<PurseAnswer>(kim, "/v1/purse")).Ok; Assert.Empty(p.Things); Assert.Equal(0, p.Coins); await TillShared.Sound(t);
    }
}
