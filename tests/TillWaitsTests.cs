using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-21: what came without his doing waits until he has seen it.</summary>
public sealed class TillWaits(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    [Fact] public async Task NothingFallsOut()
    {
        var kim = Guid.NewGuid(); var gifts = new List<string>(); for (var i = 1; i <= 130; i++) gifts.Add("gift:" + (await T.Gift(kim, i)).Ok.Order);
        var found = "found:" + (await T.Found(kim, TillFound.Visit(0))).Ok.Order; var p = await T.Purse(kim); Assert.Equal(130 * 131 / 2 + 10, p.Coins); Assert.Equal(100, p.Waits!.Length); Assert.Equal(31, p.MoreWait);        // counted at once, seen or not
        Assert.Equal(gifts.Take(100), p.Waits.Select(w => w.No)); Assert.All(p.Waits.Select((w, i) => (w, i)), x => Assert.Equal(("gift", x.i + 1L), (x.w.Why, x.w.Coins)));
        Say.Yes(await T.Seen(kim, [.. p.Waits.Select(w => w.No)])); p = await T.Purse(kim); Assert.Equal([.. gifts.Skip(100), found], p.Waits!.Select(w => w.No)); Assert.Equal(0, p.MoreWait); Assert.Equal(("found", 10L), (p.Waits![^1].Why, p.Waits[^1].Coins)); Assert.Equal(130 * 131 / 2 + 10, p.Coins); await TillShared.Sound(T);
    }
    /// <summary>What he bought and gave back himself is no news. What the bank or staff took is, with what ended.</summary>
    /// <summary>The program before this one kept his wish and not whose it was: the journal knows.</summary>
    [Theory, InlineData(true), InlineData(false)] public async Task WishFromBeforeTheUpdate(bool his)
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid(); var order = await t.Bought(kim); await t.Mood(new { never = 1.0, only = "pay-back" });
        if (his) _ = await t.GiveBack(kim, order); else _ = await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), order, "tester"));
        Assert.Equal("wish", (await t.Purse(kim)).Orders.Single().Hold); await o.Stack.Sql($"update till.lot set his_wish = null where id = {order}"); await t.Mood(new { });
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "it went back", 90); Assert.Equal(his ? 0 : 1, (await t.Purse(kim)).Waits!.Length);
    }
    /// <summary>He wished it once and the shop said no; the wish that waits now is one of staff.</summary>
    [Fact] public async Task AnOlderWishOfHis()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid(); var order = await t.Bought(kim); await t.Mood(new { denies = true }); _ = await t.GiveBack(kim, order);
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().Hold != "wish", "the shop said no"); await t.Mood(new { never = 1.0, only = "pay-back" });
        _ = await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), order, "tester")); Assert.Equal("wish", (await t.Purse(kim)).Orders.Single().Hold);
        await o.Stack.Sql($"update till.lot set his_wish = null where id = {order}"); await t.Mood(new { }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "it went back", 90); Assert.Single((await t.Purse(kim)).Waits!);
    }
    [Fact] public async Task OnlyWhatHeDidNotDo()
    {
        var kim = Guid.NewGuid(); var own = await T.Bought(kim); Assert.Equal("back", (await T.GiveBack(kim, own)).Ok.State); Assert.Empty((await T.Purse(kim)).Waits!);
        var bank = await T.Bought(kim); var hat = (await T.Spend(kim)).Ok.Id; await T.Bank(bank, why: "support"); await TillShared.Until(async () => (await T.Purse(kim)).Waits!.Length == 1, "it stands in his list");
        var w = (await T.Purse(kim)).Waits!.Single(); Assert.Equal(("back:" + bank, "back", 500L), (w.No, w.Why, w.Coins)); Assert.Equal("hat", Assert.Single(w.Ended)); Assert.NotEmpty(hat);
        var lee = Guid.NewGuid(); var staff = await T.Bought(lee); Say.Yes(await T.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), staff, "tester"))); await TillShared.Until(async () => (await T.Purse(lee)).Waits is [{ Why: "back", Ended: [] }], "staff gave it back");
        await TillShared.Sound(T);
    }
    /// <summary>He wished it, the shop said no for good, and later the bank takes the money all the same: that is news.</summary>
    [Fact] public async Task BankAfterANo()
    {
        var kim = Guid.NewGuid(); var own = await T.Bought(kim); await T.Mood(new { denies = true }); try { Assert.Equal("paid", (await T.GiveBack(kim, own)).Ok.State); } finally { await T.Mood(new { }); }
        Assert.Equal((500, 0), ((await T.Purse(kim)).Coins, (await T.Purse(kim)).Frozen)); await T.Bank(own); await TillShared.Until(async () => (await T.Purse(kim)).Waits is [{ Why: "back", Coins: 500 }], "it stands in his list"); await TillShared.Sound(T);
    }
    [Fact] public async Task SeenIsSeenOnce()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var lee = Guid.NewGuid(); t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var one = "gift:" + (await t.Gift(kim, 5)).Ok.Order; var two = "gift:" + (await t.Gift(kim, 6)).Ok.Order; Say.Yes(await t.Seen(lee, one)); Assert.Equal(2, (await t.Purse(kim)).Waits!.Length);       // nobody sees for somebody else
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => t.Seen(kim, one, one))), Say.Yes); Assert.Equal(1, await t.Stack.Ask<long>("select count(*) from till.journal where kind = 'seen'"));
        foreach (var bad in new string[][] { [], [""], ["x"], ["gift:-1"], [.. Enumerable.Range(1, 101).Select(i => "gift:" + i)] }) Say.Is(Refusals.BadRequest, await t.Seen(kim, bad));
        t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l);
        var p = await t.Purse(kim); Assert.Equal(two, Assert.Single(p.Waits!).No); Assert.Equal(11, p.Coins); Say.Yes(await t.Seen(kim, one)); Say.Yes(await t.Seen(kim, two)); Assert.Empty((await t.Purse(kim)).Waits!); await TillShared.Sound(t);
    }
}
