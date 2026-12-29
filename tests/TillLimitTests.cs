using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-11: an order given up leaves its room to others. If it is charged all the same, it is his, and what does not fit goes back.</summary>
public sealed class TillLimit
{
    static async Task Start(Shopping t) { foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); }
    static async Task Copy(Shopping t) { t.Stack.KillAll(); await t.Stack.Backup(); await Start(t); await TillShared.Ready(t); }
    static async Task Restore(Shopping t)
    {
        t.Stack.KillAll(); await t.Stack.Restore();
        foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); }
    }
    static async Task<string> State(Shopping t, Guid who, string order) => (await t.Purse(who)).Orders.Single(x => x.Order == order).State;
    static void KillTills(Shopping t) { foreach (var c in Stack.Tills) t.Stack.Kill(c); }
    static async Task Charged(Shopping t, string order) => await t.Lie((await t.Sales()).Single(x => x.Order == order) with { State = "charged", BackCents = 0 });

    /// <summary>The copy is older than the giving up, by the day or by a no. The order is as late as it was.</summary>
    [Theory, InlineData(true), InlineData(false)] public async Task OldAfterARestore(bool day)
    {
        await using var o = await OwnTill.Make(new() { ["MostCoins"] = "1000" }); var t = o.T; var kim = Guid.NewGuid(); var late = (await t.Buy(kim)).Ok.Order; await Copy(t);
        if (day) await t.MoveClock(TimeSpan.FromHours(25)); else await t.Refuse(late);
        await TillShared.Until(async () => await State(t, kim, late) == "failed", "given up"); await t.Bought(kim); await t.Bought(kim);
        KillTills(t); await Charged(t, late); await Restore(t); Assert.Equal("failed", await t.Stack.Ask<string>($"select state from till.orders where id = {late}")); await Start(t);
        await TillShared.Until(async () => await State(t, kim, late) == "back", "it went back", 90);
        Assert.Equal((1000, 0), ((await t.Purse(kim)).Coins, (await t.Purse(kim)).Frozen)); await TillShared.Sound(t);
    }
    /// <summary>Given up after a day, and charged when there is no room for it any more: his, frozen at once, and it goes back by itself. A restore in the middle changes nothing.</summary>
    [Fact] public async Task ChargedTooLateGoesBack()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1", ["MostCoins"] = "1000" }); var t = o.T; var kim = Guid.NewGuid(); var late = (await t.Buy(kim)).Ok.Order;
        await t.MoveClock(TimeSpan.FromHours(25)); await TillShared.Until(async () => await State(t, kim, late) == "failed", "given up"); for (var i = 0; i < 2; i++) await t.Bought(kim); await Copy(t);
        await t.Mood(new { never = 1.0, only = "pay-back" }); await Charged(t, late); await TillShared.Until(async () => await State(t, kim, late) == "paid", "it counts");
        var p = await t.Purse(kim); Assert.Equal((1000, 500), (p.Coins, p.Frozen)); var h = Assert.Single((await t.State()).Held); Assert.Equal((late, "wish", "over-limit"), (h.Order, h.Hold, h.Why));
        await Restore(t); Assert.Equal("500 wish over-limit", await t.Stack.Ask<string>($"select free || ' ' || hold || ' ' || hold_why from till.lot where id = {late}"));
        await Start(t); await TillShared.Until(async () => await State(t, kim, late) == "back", "it went back");        // the shop, started anew, has a good day again
        p = await t.Purse(kim); Assert.Equal((1000, 0), (p.Coins, p.Frozen)); Assert.Equal(1, (await t.Sales()).Single(x => x.Order == late).Paybacks); await TillShared.Sound(t);
    }
    /// <summary>The shop had said something about it that cannot be true. A person looks first, room or no room.</summary>
    [Fact] public async Task DoubtGoesFirst()
    {
        await using var o = await OwnTill.Make(new() { ["MostCoins"] = "500" }); var t = o.T; var kim = Guid.NewGuid(); var late = (await t.Buy(kim)).Ok.Order; var was = (await t.Sales()).Single(x => x.Order == late);
        await t.Lie(was with { State = "back", BackCents = 100 }); await TillShared.Until(async () => await State(t, kim, late) == "failed", "given up"); Say.Yes(await t.Send<Yes>("/staff/till/unlock", new UnlockAsk(Guid.NewGuid().ToString(), late, ["not said"], "tester")));
        await t.Bought(kim); await Charged(t, late); await TillShared.Until(async () => await State(t, kim, late) == "paid", "it counts");
        var h = Assert.Single((await t.State()).Held); Assert.Equal((late, "staff", "odd-word"), (h.Order, h.Hold, h.Why)); await Task.Delay(3000, TestContext.Current.CancellationToken); Assert.Equal(0, (await t.Sales()).Single(x => x.Order == late).Paybacks); await TillShared.Sound(t);
    }
    /// <summary>The shop refuses to take it back: he has paid, so the coins stay his, above the limit.</summary>
    [Fact] public async Task RefusedPaybackStaysHis()
    {
        await using var o = await OwnTill.Make(new() { ["MostCoins"] = "500" }); var t = o.T; var kim = Guid.NewGuid(); var late = (await t.Buy(kim)).Ok.Order; await t.Refuse(late);
        await TillShared.Until(async () => await State(t, kim, late) == "failed", "given up"); await t.Bought(kim); await t.Mood(new { denies = true }); await Charged(t, late);
        await TillShared.Until(async () => (await t.Purse(kim)) is { Coins: 1000, Frozen: 0 }, "it stays his", 60); Assert.True(await t.Stack.Ask<bool>($"select denied from till.lot where id = {late}")); Say.Is(Refusals.PurseFull, await t.Buy(kim)); await TillShared.Sound(t);
    }
}
