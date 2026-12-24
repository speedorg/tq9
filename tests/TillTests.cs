using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;
using Online.Till;

namespace Online.Tests;

/// <summary>One till for all tests that do not break it. The pretend shop has only good days here.</summary>
public sealed class TillShared : IAsyncLifetime
{
    public Stack Stack { get; private set; } = null!;
    public Shopping T { get; private set; } = null!;
    public async ValueTask InitializeAsync() { Stack = await Own.New(till: true); T = new(Stack); try { await Ready(T); } catch { await Own.End(Stack); throw; } }
    public async ValueTask DisposeAsync() => await Own.End(Stack);
    public static async Task Ready(Shopping t) { for (var i = 0; i < 100; i++) { if ((await t.State()).SalesUntil != null) return; await Task.Delay(100); } Assert.Fail("the sales stay shut"); }
    public static async Task Until(Func<Task<bool>> so, string what, int seconds = 30) { for (var i = 0; i < seconds * 5; i++) { if (await so()) return; await Task.Delay(200); } Assert.Fail("did not come true: " + what); }
    /// <summary>What must be so whatever happened: the books add up, and the shop never paid back twice.</summary>
    public static async Task Sound(Shopping t)
    {
        await using var c = new NpgsqlConnection(await t.Stack.AdminLine()); await c.OpenAsync(); await using var x = await c.BeginTransactionAsync();
        Assert.Null(await Books.Check(new Tx(c, x, DateTimeOffset.UtcNow, new Chance(), "till"))); Assert.All(await t.Sales(), s => Assert.True(s.Paybacks <= 1, $"order {s.Order} was paid back {s.Paybacks} times"));
        foreach (var copy in Stack.Tills) { using var r = new StreamReader(new FileStream(t.Stack.Log(copy), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); Assert.DoesNotContain((await r.ReadToEndAsync()).Split('\n'), l => l.Contains(" fail: ") && !l.Contains("SHUT")); }      // nothing we did not think of
    }
}
/// <summary>A till for one test alone.</summary>
public sealed class OwnTill : IAsyncDisposable
{
    public required Stack Stack { get; init; }
    public required Shopping T { get; init; }
    public Task<Person> Enter() => new Client(Stack).Enter("kim");
    public static async Task<OwnTill> Make(Dictionary<string, string>? more = null, bool keeper = false) { var s = await Own.New(more, till: true, keeper: keeper); var t = new Shopping(s); try { await TillShared.Ready(t); } catch { await Own.End(s); throw; } return new() { Stack = s, T = t }; }
    public async ValueTask DisposeAsync() => await Own.End(Stack);
}

public sealed class TillBuy(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact] public async Task CoinsOnceHoweverOftenHeAsks()
    {
        var kim = Guid.NewGuid(); var request = Guid.NewGuid();
        var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => T.Buy(kim, request: request))); var order = Assert.Single(all.Select(a => a.Ok.Order).Distinct());
        Assert.Equal(0, (await T.Purse(kim)).Coins); await T.Agree(order);
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => T.Finish(kim, order))), a => Assert.Equal("paid", a.Ok.State));
        var p = await T.Purse(kim); Assert.Equal(500, p.Coins); Assert.Equal("paid", Assert.Single(p.Orders).State); Say.Is(Refusals.BadRequest, await T.Buy(kim, "middle", 999, request)); await TillShared.Sound(T);
    }
    [Fact] public async Task NothingWithoutHisYes()
    {
        var kim = Guid.NewGuid(); var a = (await T.Buy(kim)).Ok; Assert.Equal("asked", (await T.Finish(kim, a.Order)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
        await T.Refuse(a.Order); Assert.Equal("failed", (await T.Finish(kim, a.Order)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
    }
    [Fact] public async Task PriceHeSaw()
    {
        var kim = Guid.NewGuid(); Say.Is(Refusals.PriceChanged, await T.Buy(kim, cents: 498)); Say.Is(Refusals.PriceChanged, await T.Buy(kim, cents: long.MaxValue)); Say.Is(Refusals.NoSuchWare, await T.Buy(kim, "nothing"));
        await T.Bought(kim); Say.Is(Refusals.PriceChanged, await T.Spend(kim, "hat", 299)); Say.Is(Refusals.PriceChanged, await T.Spend(kim, "hat", long.MinValue)); Say.Is(Refusals.NoSuchWare, await T.Spend(kim, "nothing")); Assert.Equal(500, (await T.Purse(kim)).Coins);
    }
    [Fact] public async Task PurseHasALimit()
    {
        var kim = Guid.NewGuid(); for (var i = 0; i < 7; i++) await T.Bought(kim, "big", 4999);
        var open = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => T.Buy(kim, "small", 499))); Assert.Equal(5, open.Count(a => a.No == null)); Assert.All(open.Where(a => a.No != null), a => Assert.Equal(Refusals.TooMany, a.Refusal));
        var lee = Guid.NewGuid(); for (var i = 0; i < 7; i++) await T.Bought(lee, "big", 4999);
        Say.Is(Refusals.PurseFull, await T.Buy(lee, "big", 4999)); Assert.Equal(45_500, (await T.Purse(lee)).Coins);
    }
    [Fact] public async Task ShopSaysSomethingElse()
    {
        var kim = Guid.NewGuid(); var o = (await T.Buy(kim)).Ok.Order; await T.Lie(new(o, "", "small", "charged", 1, 0, 0, true, default)); Assert.Equal("failed", (await T.Finish(kim, o)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
        await T.Lie(new("9223372036854775806", "", "small", "charged", 499, 0, 0, true, default)); await T.Lie(new("rubbish", "", "small", "charged", 499, 0, 0, true, default));
        await TillShared.Until(async () => (await T.State()).Strange.Select(x => x.Order).Intersect([o, "9223372036854775806", "rubbish"]).Count() == 3, "staff see all three");
    }
}

public sealed class TillSpend(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    [Fact] public async Task TwoHundredAtOnceSpendWhatIsThere()
    {
        var kim = Guid.NewGuid(); await T.Bought(kim); await T.Bought(kim);                                       // 1000 coins, a hat is 300
        var all = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => T.Spend(kim))); Assert.Equal(3, all.Count(a => a.No == null)); Assert.All(all.Where(a => a.No != null), a => Assert.Equal(Refusals.NotEnough, a.Refusal));
        var p = await T.Purse(kim); Assert.Equal(100, p.Coins); Assert.Equal(3, p.Things.Length); await TillShared.Sound(T);
    }
    [Fact] public async Task SameRequestIsOneThing()
    {
        var kim = Guid.NewGuid(); await T.Bought(kim); var r = Guid.NewGuid(); var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => T.Spend(kim, request: r)));
        Assert.Single(all.Select(a => a.Ok.Id).Distinct()); Assert.Single(all, a => !a.Ok.Again); Assert.Equal(200, (await T.Purse(kim)).Coins); Say.Is(Refusals.BadRequest, await T.Spend(kim, "pin", request: r));
        var lee = Guid.NewGuid(); await T.Bought(lee); Assert.False((await T.Spend(lee, request: r)).Ok.Again);     // his own numbers, not everybody's
    }
    [Fact] public async Task NobodyElsesOrder()
    {
        var kim = Guid.NewGuid(); var lee = Guid.NewGuid(); var o = await T.Bought(kim); Say.Is(Refusals.NoSuchOrder, await T.GiveBack(lee, o)); Say.Is(Refusals.NoSuchOrder, await T.Finish(lee, o)); Say.Is(Refusals.NotEnough, await T.Spend(lee));
        foreach (var bad in new[] { "", "-1", "0", "x", "99999999999999999999" }) Say.Is(Refusals.NoSuchOrder, await T.GiveBack(kim, bad)); Assert.Equal(500, (await T.Purse(kim)).Coins);
    }
    [Fact] public async Task OnlyDoorAndStaff()
    {
        var kim = Guid.NewGuid(); Say.Is(Refusals.BadKey, await T.Send<PurseAnswer>("/v1/purse", null, kim, auth: "Door " + new string('0', 64))); Say.Is(Refusals.BadKey, await T.Send<PurseAnswer>("/v1/purse", null, kim, auth: "Door " + s.Stack.TillKey("staff")));
        Say.Is(Refusals.BadKey, await T.Send<TillAnswer>("/staff/till", auth: "Staff " + s.Stack.TillKey("door"))); Say.Is(Refusals.BadKey, await T.Send<TillAnswer>("/staff/till", auth: "Staff " + s.Stack.StaffKey)); Say.Is(Refusals.BadRequest, await T.Send<PurseAnswer>("/v1/purse"));
        var till = Pg.With(await Pg.Admin(), s.Stack.Database, "till", Pg.Password("till")); var door = Pg.With(await Pg.Admin(), s.Stack.Database, "door", Pg.Password("door"));
        foreach (var sql in new[] { "select * from door.account", "select * from shell.journal", "delete from till.journal", "update till.journal set body = '{}'", "update till.part set coins = 1", "delete from till.orders", "update till.pack set cents = 1", "insert into till.thing values ('x', 1, true)", "create table till.x (i int)" })
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => Pg.Sql(till, sql))).SqlState);
        foreach (var sql in new[] { "select * from till.lot", "update till.lot set free = 1", "insert into till.purse values (gen_random_uuid())" }) Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => Pg.Sql(door, sql))).SqlState);
    }
    [Fact] public async Task Gift()
    {
        var kim = Guid.NewGuid(); var r = Guid.NewGuid().ToString(); GiftAsk Of(long coins) => new(r, kim.ToString(), coins, "tester", "sorry");
        foreach (var bad in new[] { 0, -5, 1_000_001, long.MaxValue }) Say.Is(Refusals.BadRequest, await T.Send<OrderAnswer>("/staff/till/gift", Of(bad))); Say.Is(Refusals.PurseFull, await T.Send<OrderAnswer>("/staff/till/gift", Of(50_001)));
        Assert.Equal((await T.Send<OrderAnswer>("/staff/till/gift", Of(400))).Ok.Order, (await T.Send<OrderAnswer>("/staff/till/gift", Of(400))).Ok.Order); Assert.Equal(400, (await T.Purse(kim)).Coins); Say.Yes(await T.Spend(kim)); await TillShared.Sound(T);
    }
}

public sealed class TillBack(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    /// <summary>500 + 500 coins. A coat of 900 hangs on both; a pin hangs on the second alone.</summary>
    [Fact] public async Task UndoesTheWholeSpending()
    {
        var kim = Guid.NewGuid(); var one = await T.Bought(kim); var two = await T.Bought(kim); var r = Guid.NewGuid(); Say.Yes(await T.Spend(kim, "coat", request: r)); Say.Yes(await T.Spend(kim, "pin")); Assert.Equal(99, (await T.Purse(kim)).Coins);
        Assert.Equal("back", (await T.GiveBack(kim, one)).Ok.State); var p = await T.Purse(kim); Assert.Equal(499, p.Coins); Assert.Equal("pin", Assert.Single(p.Things).Thing);
        var late = (await T.Spend(kim, "coat", request: r)).Ok; Assert.True(late.Again); Assert.NotNull(late.Ended); Assert.Equal(499, (await T.Purse(kim)).Coins);                              // the old request buys nothing anew
        Assert.Equal("back", (await T.GiveBack(kim, one)).Ok.State); Assert.Equal("back", (await T.GiveBack(kim, two)).Ok.State); p = await T.Purse(kim); Assert.Equal(0, p.Coins); Assert.Empty(p.Things); await TillShared.Sound(T);
    }
    [Fact] public async Task BankTakesItBack()
    {
        var kim = Guid.NewGuid(); var one = await T.Bought(kim); await T.Bought(kim); Say.Yes(await T.Spend(kim, "coat")); await T.Bank(one);
        await TillShared.Until(async () => (await T.Purse(kim)) is { Coins: 500, Things.Length: 0 }, "the report brings it"); await TillShared.Sound(T);
    }
    [Fact] public async Task PartGoesToAPerson()
    {
        var kim = Guid.NewGuid(); var o = await T.Bought(kim); await T.Bank(o, 100); await TillShared.Until(async () => (await T.Purse(kim)) is { Coins: 0, Frozen: 500 }, "the lot is frozen"); Say.Is(Refusals.NotEnough, await T.Spend(kim)); Say.Is(Refusals.Frozen, await T.GiveBack(kim, o));
        Assert.Equal("part-refund", (await T.State()).Held.Single(h => h.Order == o).Why); Assert.Equal(100, (await T.State()).Held.Single(h => h.Order == o).BackCents); var once = new ReleaseAsk(Guid.NewGuid().ToString(), o, 100, "tester"); await T.Bank(o, 101); Say.Is(Refusals.AmountChanged, await T.Send<Yes>("/staff/till/release", once)); once = once with { Back = 101 }; Say.Yes(await T.Send<Yes>("/staff/till/release", once)); await Task.Delay(5000, TestContext.Current.CancellationToken);
        Assert.Equal(500, (await T.Purse(kim)).Coins); await T.Bank(o, 200); await TillShared.Until(async () => (await T.Purse(kim)).Frozen == 500, "a further part freezes again"); Say.Yes(await T.Send<Yes>("/staff/till/release", once)); Assert.Equal(500, (await T.Purse(kim)).Frozen); await TillShared.Sound(T);
    }
    /// <summary>TILL-10: a word of the shop that does not fit our order frees nothing.</summary>
    [Fact] public async Task WordThatDoesNotFitFreesNothing()
    {
        var kim = Guid.NewGuid(); var o = await T.Bought(kim); await T.Bank(o, 100); await TillShared.Until(async () => (await T.Purse(kim)).Frozen == 500, "the lot is frozen"); var was = (await T.Sales()).Single(x => x.Order == o);
        await T.Lie(was with { Cents = 999, BackCents = 200 }); Say.Is(Refusals.Frozen, await T.Send<Yes>("/staff/till/release", new ReleaseAsk(Guid.NewGuid().ToString(), o, 100, "tester"))); Assert.Equal(500, (await T.Purse(kim)).Frozen);
        await T.Lie(was with { State = "back", BackCents = 0 }); await TillShared.Until(async () => (await T.State()).Strange.Count(x => x.Order == o) > 1, "a person reads it"); Assert.Equal(500, (await T.Purse(kim)).Frozen); await T.Lie(was); await TillShared.Sound(T);
    }
    /// <summary>TILL-4: a word about money that went back, and that cannot be true, stays a doubt of this order until a person has judged it: through a wish and a no, before the first credit, and through a restore.</summary>
    [Fact] public async Task DoubtStaysUntilJudged()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "0.5" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var good = (await t.Sales()).Single(); Task<Said<Yes>> Free(string which, params string[] words) => t.Send<Yes>("/staff/till/release", new ReleaseAsk(Guid.NewGuid().ToString(), which, 0, "tester", words));
        var odd = good with { State = "part", BackCents = 900 }; await t.Lie(odd); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "money may be back: frozen"); Assert.Equal((0, "odd-word"), ((await t.State()).Held.Single().BackCents, (await t.State()).Held.Single().Why)); Say.Is(Refusals.Frozen, await Free(id, "part 499 900"));
        await t.Lie(good); await t.Mood(new { denies = true }); Say.Yes(await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), id, "tester"))); await TillShared.Until(async () => (await t.State()).Held.Single() is { Hold: "staff", Why: "odd-word" }, "the no frees nothing"); await t.Mood(new { });
        Say.Is(Refusals.AmountChanged, await Free(id)); Assert.Equal(["part 499 900"], (await t.State()).Held.Single().Doubts); Say.Yes(await Free(id, "part 499 900")); await t.Lie(odd); await Task.Delay(3000, TestContext.Current.CancellationToken); Assert.Equal(500, (await t.Purse(kim)).Coins);       // this very word was judged
        await t.Lie(good with { State = "failed", BackCents = 499 }); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "another word"); await t.Lie(good); Say.Yes(await Free(id, "failed 499 499"));
        await t.Lie(good with { State = new string('x', 5000) }); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "a word nobody knows about paid coins"); await t.Lie(good); var no = await Free(id); Say.Is(Refusals.AmountChanged, no); Say.Yes(await Free(id, no.No!.Which!)); await t.Lie(odd); await Task.Delay(3000, TestContext.Current.CancellationToken); Assert.Equal(500, (await t.Purse(kim)).Coins); await t.Lie(good); await t.Bank(id, 200); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "a real part is noticed");
        var lee = Guid.NewGuid(); var p = (await t.Buy(lee)).Ok.Order; await t.Agree(p); var was = (await t.Sales()).Single(x => x.Order == p); await t.Lie(was with { State = "refunded", BackCents = 499 }); Assert.Equal("failed", (await t.Finish(lee, p)).Ok.State);
        await t.Lie(was with { State = "charged", BackCents = 0 }); await TillShared.Until(async () => (await t.Finish(lee, p)).Value?.State == "paid", "paid all the same"); Assert.Equal((0, 500), ((await t.Purse(lee)).Coins, (await t.Purse(lee)).Frozen)); await TillShared.Sound(t);
    }
    [Fact] public async Task TwentyAskAtOnce()
    {
        var kim = Guid.NewGuid(); var o = await T.Bought(kim); Say.Yes(await T.Spend(kim)); await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => T.GiveBack(kim, o)));
        await TillShared.Until(async () => (await T.Purse(kim)).Orders.Single().State == "back", "given back"); Assert.Equal(1, (await T.Sales()).Single(x => x.Order == o).Paybacks); Assert.Empty((await T.Purse(kim)).Things); await TillShared.Sound(T);
    }
}

public sealed class TillTrouble
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;

    /// <summary>TILL-2, 3, 4: every kind of bad day at once, and in the end each paid cent is either coins or went back.</summary>
    [Fact] public async Task ShopHasBadDays()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var people = Enumerable.Range(0, 30).Select(_ => Guid.NewGuid()).ToArray(); var orders = new System.Collections.Concurrent.ConcurrentBag<(Guid Who, string Order)>();
        await t.Mood(new { never = 0.1, late = 0.2, lateBy = 1500, lost = 0.2, twice = 0.2, down = 0.1 });
        await Parallel.ForEachAsync(people, new ParallelOptions { MaxDegreeOfParallelism = 10, CancellationToken = Stop }, async (who, _) =>
        {
            for (var n = 0; n < 3; n++)
            {
                var r = Guid.NewGuid(); Said<OrderAnswer> a; do a = await t.Buy(who, request: r); while (a.Refusal == Refusals.ShopAway);
                orders.Add((who, a.Ok.Order)); await t.Agree(a.Ok.Order); var f = await t.Finish(who, a.Ok.Order); if (f.No != null) Say.Is(Refusals.ShopAway, f);
                await t.Spend(who); if (n == 1) await t.GiveBack(who, a.Ok.Order);
            }
        });
        await t.Mood(new { }); foreach (var (who, id) in orders) _ = (await t.Finish(who, id)).Ok;
        await TillShared.Until(async () => (await t.State()).Held.Length == 0, "every wish is carried out", 90);
        var sales = (await t.Sales()).ToDictionary(x => x.Order); foreach (var who in people) foreach (var x in (await t.Purse(who)).Orders) Assert.Equal(sales[x.Order].State == "charged" ? "paid" : sales[x.Order].State, x.State);
        Assert.Equal(90, sales.Count); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: the shop does not answer. The coins stay frozen, the wish stays, and it is one payback in the end.</summary>
    [Fact] public async Task WishWaitsForTheShop()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Mood(new { never = 1.0, only = "pay-back" });
        Assert.Equal("paid", (await t.GiveBack(kim, id)).Ok.State); Assert.Equal(500, (await t.Purse(kim)).Frozen); Say.Is(Refusals.NotEnough, await t.Spend(kim)); Assert.Equal("wish", (await t.State()).Held.Single().Hold);
        await Task.Delay(6000, Stop); Assert.Equal(500, (await t.Purse(kim)).Frozen); Assert.Equal(0, (await t.Sales()).Single().Paybacks);
        await t.Mood(new { lost = 1.0, only = "pay-back" }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "done, though its answer was lost"); Assert.Equal(1, (await t.Sales()).Single().Paybacks); await TillShared.Sound(t);
    }
    [Fact] public async Task ShopSaysNo()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Mood(new { denies = true }); Assert.Equal("paid", (await t.GiveBack(kim, id)).Ok.State);
        Assert.Equal(500, (await t.Purse(kim)).Coins); Say.Is(Refusals.TooLate, await t.GiveBack(kim, id)); Say.Yes(await t.Spend(kim)); await TillShared.Sound(t);
    }
    /// <summary>TILL-7, 10: a part went back, staff wish the rest, the shop says no: a person looks at it again, it does not hang for ever.</summary>
    [Fact] public async Task NoAfterAPart()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Bank(id, 100); await TillShared.Until(async () => (await t.State()).Held.Length == 1, "frozen"); await t.Mood(new { denies = true });
        var wish = new StaffOrderAsk(Guid.NewGuid().ToString(), id, "tester"); Say.Yes(await t.Send<Yes>("/staff/till/give-back", wish)); await TillShared.Until(async () => (await t.State()).Held.Single() is { Hold: "staff", Why: "part-refund" }, "back to a person");
        Say.Yes(await t.Send<Yes>("/staff/till/give-back", wish)); Assert.Equal("staff", (await t.State()).Held.Single().Hold); Say.Yes(await t.Send<Yes>("/staff/till/release", new ReleaseAsk(Guid.NewGuid().ToString(), id, 100, "tester"))); Assert.Equal(500, (await t.Purse(kim)).Coins); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: a wish waits, and meanwhile the bank takes a part back: the wish is still carried out.</summary>
    [Fact] public async Task PartDoesNotEndAWish()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Mood(new { never = 1.0, only = "pay-back" }); Assert.Equal("paid", (await t.GiveBack(kim, id)).Ok.State);
        await t.Bank(id, 100); await TillShared.Until(async () => await o.Stack.Ask<long>("select part_cents from till.orders") == 100, "the part is heard"); Assert.Equal("wish", (await t.State()).Held.Single().Hold);
        await t.Mood(new { }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the wish goes on"); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: the bank took the money back and we have not heard it yet; then he gives back. A shop that pays as often as it is asked still pays once.</summary>
    [Fact] public async Task BankWasFaster()
    {
        await using var o = await OwnTill.Make(new() { ["ReportSeconds"] = "60" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Bank(id);
        Assert.Equal("back", (await t.GiveBack(kim, id)).Ok.State); Assert.Equal(1, (await t.Sales()).Single().Paybacks); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: the shop names another sum than ours while a wish waits: no call goes out, staff see it, and the wish goes on when the sum is right again.</summary>
    [Fact] public async Task WrongSumIsNotPaidBack()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "0.5" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var was = (await t.Sales()).Single(); await t.Lie(was with { Cents = 999 });
        Assert.Equal("paid", (await t.GiveBack(kim, id)).Ok.State); await Task.Delay(4000, Stop); Assert.Equal(0, (await t.Sales()).Single().Paybacks); Assert.Equal(500, (await t.Purse(kim)).Frozen); Assert.Contains((await t.State()).Strange, x => x.Order == id);
        await t.Lie(was with { State = "part", BackCents = 0 }); await Task.Delay(4000, Stop); Assert.Equal(0, (await t.Sales()).Single().Paybacks);       // a part, but none went back: no word to act on
        await t.Lie(was); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the wish goes on"); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: the shop says no, and then something that does not fit: his coins stay frozen, the wish goes on.</summary>
    [Fact] public async Task NoWithAWrongWordFreesNothing()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "3" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var was = (await t.Sales()).Single();
        await t.Mood(new { denies = true, late = 1.0, lateBy = 1500, only = "pay-back" }); var ask = t.GiveBack(kim, id); await Task.Delay(700, Stop); await t.Lie(was with { Cents = 999 }); await ask; Assert.Equal(500, (await t.Purse(kim)).Frozen);
        await t.Lie(was); await t.Mood(new { }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the wish goes on"); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: staff ask once more while the shop still thinks about his own wish: its no to the first ends the second not.</summary>
    [Fact] public async Task LateNoEndsNoNewerWish()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "3" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim);
        await t.Mood(new { denies = true, late = 1.0, lateBy = 1500, only = "pay-back" }); var ask = t.GiveBack(kim, id); await Task.Delay(700, Stop); Say.Yes(await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), id, "tester"))); await ask; Assert.Equal(500, (await t.Purse(kim)).Frozen);
        await t.Mood(new { }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the wish of staff goes on"); await TillShared.Sound(t);
    }
    /// <summary>TILL-9: the sales shut while somebody stands before the shop's window: his money is not taken. Open again, it goes on.</summary>
    [Fact] public async Task ShutTakesNoMoney()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = (await t.Buy(kim)).Ok.Order; await t.Agree(id); Task<Said<Yes>> Sales(bool open) => t.Send<Yes>("/staff/till/sales", new SalesAsk(Guid.NewGuid().ToString(), open, "tester"));
        Say.Yes(await Sales(false)); Say.Is(Refusals.SalesShut, await t.Finish(kim, id)); Assert.Equal("begun", (await t.Sales()).Single().State);
        Say.Yes(await Sales(true)); await TillShared.Ready(t); Assert.Equal("paid", (await t.Finish(kim, id)).Ok.State); await TillShared.Sound(t);
    }
    /// <summary>TILL-4: a line of the report that cannot be booked, or one that is dated next year, hides none after it.</summary>
    [Fact] public async Task BrokenLineHidesNothing()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Lie(new("a\0b", "", "small", "charged", 499, 0, 0, true, default)); await t.Lie(new("4712", "", "torn", "charged", 499, 0, 0, true, default)); await t.Lie(new("4713", "", "nothing", "charged", 499, 0, 0, true, default)); await t.Lie(new("4711", "", "small", "charged", 499, 0, 0, true, DateTimeOffset.UtcNow.AddYears(1)));
        await TillShared.Until(async () => (await t.State()).Strange.Any(x => x.Order == "4711"), "the line from next year is read"); await Task.Delay(3000, Stop); await t.Bank(id);
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the line after it is heard");
    }
    /// <summary>TILL-11: an order given up after a day counts no longer against his limit, so his late yes takes no money.</summary>
    [Fact] public async Task OldOrderIsNotCharged()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = (await t.Buy(kim)).Ok.Order; await t.MoveClock(TimeSpan.FromHours(25)); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "failed", "given up");
        await t.Agree(id); Assert.Equal("failed", (await t.Finish(kim, id)).Ok.State); Assert.Equal("begun", (await t.Sales()).Single().State); await TillShared.Sound(t);
    }
    /// <summary>TILL-10: a flood of paybacks nobody here asked for stops at 20 an hour; the rest is frozen until a person lets it through.</summary>
    [Fact] public async Task FloodOfPaybacks()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var all = await Task.WhenAll(Enumerable.Range(0, 30).Select(async _ => { var who = Guid.NewGuid(); return (Who: who, Order: await t.Bought(who)); })); foreach (var x in all) await t.Bank(x.Order);
        await TillShared.Until(async () => (await t.State()).Held.Count(h => h.Why == "many-backs") == 10, "ten wait"); Assert.Equal(20L, await o.Stack.Ask<long>("select count(*) from till.orders where state = 'back'"));
        // an hour later the shop tells it again: nobody has looked yet, so they still wait, and nobody frees them by mistake
        await t.MoveClock(TimeSpan.FromMinutes(61)); await Task.Delay(5000, Stop); var held = (await t.State()).Held; Assert.Equal(10, held.Length); Say.Is(Refusals.Frozen, await t.Send<Yes>("/staff/till/release", new ReleaseAsk(Guid.NewGuid().ToString(), held[0].Order, 0, "tester")));
        Say.Yes(await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), held[0].Order, "tester"))); await TillShared.Until(async () => (await t.State()).Held.Length == 9, "one alone is booked");
        // a late report of a part does not turn "all of it is gone" into something a person may free
        await t.Lie((await t.Sales()).Single(x => x.Order == held[1].Order) with { State = "part", BackCents = 100 }); await TillShared.Until(async () => await o.Stack.Ask<long>($"select part_cents from till.orders where id = {held[1].Order}") == 100, "the part is heard"); Assert.Equal("many-backs", (await t.State()).Held.Single(h => h.Order == held[1].Order).Why);
        await t.Lie((await t.Sales()).Single(x => x.Order == held[1].Order) with { State = "back", BackCents = 499 });
        Say.Yes(await t.Send<Yes>("/staff/till/let", new LetAsk(Guid.NewGuid().ToString(), "tester"))); await TillShared.Until(async () => (await t.State()).Held.Length == 0, "let through"); Assert.Equal(30L, await o.Stack.Ask<long>("select count(*) from till.orders where state = 'back'")); await TillShared.Sound(t);
    }
    /// <summary>TILL-9: books that do not add up shut the sales; a clean check brings it back; without any check they end by itself.</summary>
    [Fact] public async Task SalesNeedCleanBooks()
    {
        await using var o = await OwnTill.Make(new() { ["CheckSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid(); await t.Bought(kim); await o.Stack.Sql("update till.lot set free = free - 1");
        await TillShared.Until(async () => (await t.State()) is { SalesUntil: null, Why: { } w } && w.StartsWith("books: lot"), "seen"); Say.Is(Refusals.SalesShut, await t.Buy(kim)); await o.Stack.Sql("update till.lot set free = free + 1"); await TillShared.Until(async () => (await t.Buy(kim)).No == null, "open again");
        Say.Yes(await t.Send<Yes>("/staff/till/sales", new SalesAsk(Guid.NewGuid().ToString(), false, "tester"))); await Task.Delay(2500, Stop); Say.Is(Refusals.SalesShut, await t.Buy(kim)); Say.Yes(await t.Send<Yes>("/staff/till/sales", new SalesAsk(Guid.NewGuid().ToString(), true, "tester"))); await TillShared.Until(async () => (await t.Buy(kim)).No == null, "opened");
        await o.Stack.Sql("update till.sales set until = now() - interval '1 second', checked = now() + interval '1 day'"); Say.Is(Refusals.SalesShut, await t.Buy(kim));
    }
    /// <summary>TILL-11: the largest numbers there are stop the act and change nothing.</summary>
    [Fact] public async Task SumsNeverWrap()
    {
        await using var o = await OwnTill.Make(new() { ["MostCoins"] = long.MaxValue.ToString() }); var t = o.T; var kim = Guid.NewGuid(); await t.Bought(kim);
        foreach (var sql in new[] { "update till.thing set coins = 4611686018427387904", "update till.pack set coins = 4611686018427387904", "update till.lot set size = 9223372036854775807, free = 9223372036854775807", "update till.lot set free = -1", "update till.lot set free = size + 1", "insert into till.part select id, 1, -1 from till.spending" })
            Assert.Contains((await Assert.ThrowsAsync<PostgresException>(() => o.Stack.Sql(sql + (sql.StartsWith("insert") ? "; insert into till.part values (gen_random_uuid(), 1, -1)" : "")))).SqlState, new[] { "23514", "23503" });
        Assert.Throws<OverflowException>(() => new[] { long.MaxValue, 1 }.Sum()); Assert.Equal(500, (await t.Purse(kim)).Coins);
    }
}

public sealed class TillRestore
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    /// <summary>TILL-8: a copy from before everything is put back. The journal alone brings back orders, coins, things, wishes and what ended.</summary>
    [Fact] public async Task FromTheJournalAlone()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var (t, s) = (o.T, o.Stack); var (kim, lee, ann, bob) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var kims = await t.Bought(kim); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        await t.Bought(kim); var r = Guid.NewGuid(); Say.Yes(await t.Spend(kim, "coat", request: r));                     // hangs on a lot of the copy and on one after it
        var l1 = await t.Bought(lee); await t.Bought(lee); Say.Yes(await t.Spend(lee, "coat")); Say.Yes(await t.Spend(lee, "pin")); Assert.Equal("back", (await t.GiveBack(lee, l1)).Ok.State);
        var bobs = await t.Bought(bob); var paid = (await t.Buy(ann)).Ok.Order; await t.Agree(paid); await t.Mood(new { lost = 1.0, only = "charge,order,report" }); Say.Is(Refusals.ShopAway, await t.Finish(ann, paid));         // she paid and nobody told us
        await t.Mood(new { never = 1.0, only = "pay-back,charge,order,report" }); Assert.Equal("paid", (await t.GiveBack(bob, bobs)).Ok.State);
        var was = await Task.WhenAll(new[] { kim, lee }.Select(t.Purse));
        s.KillAll(); await s.Restore(); var said = await s.StartAll(); Assert.Contains(said, l => l.Contains("old-copy")); Say.Is(Refusals.Shut, await new Shopping(s) { Patience = 0 }.Send<PurseAnswer>("/v1/purse", null, kim)); s.KillAll();
        var (code, opened) = await s.Open(till: true); Assert.True(code == 0, opened); Assert.Equal("wish", await s.Ask<string>($"select hold from till.lot where id = {bobs}")); Assert.Equal("asked", await s.Ask<string>($"select state from till.orders where id = {paid}")); Assert.Equal("back", await s.Ask<string>($"select state from till.orders where id = {l1}"));
        Assert.StartsWith("READY", await s.Start("shop")); await t.Mood(new { never = 1.0 }); foreach (var c in new[] { "a", "b", "till-a", "till-b" }) Assert.StartsWith("READY", await s.Start(c));
        Assert.Equal(JsonSerializer.Serialize(was), JsonSerializer.Serialize(await Task.WhenAll(new[] { kim, lee }.Select(t.Purse)))); Assert.True((await t.Spend(kim, "coat", request: r)).Ok.Again);
        await Task.Delay(3000, Stop); Say.Is(Refusals.SalesShut, await t.Buy(kim));                                      // nothing is sold before the shop told what it did meanwhile
        await t.Mood(new { }); await TillShared.Until(async () => (await t.Purse(ann)).Coins == 500, "her coins are found"); await TillShared.Until(async () => (await t.Purse(bob)).Orders.Single().State == "back", "his wish goes on");
        Assert.Equal("back", (await t.GiveBack(kim, kims)).Ok.State); var p = await t.Purse(kim); Assert.Equal(500, p.Coins); Assert.Empty(p.Things); await TillShared.Ready(t); Say.Yes(await t.Buy(kim)); await TillShared.Sound(t);
    }
    /// <summary>TILL-4, 8: a doubt comes back from the journal, and so does what was judged; an order it ended is not charged later.</summary>
    [Fact] public async Task DoubtComesBack()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var (t, s) = (o.T, o.Stack); var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); var one = await t.Bought(kim); var two = await t.Bought(kim); var open = (await t.Buy(lee)).Ok.Order; await t.Agree(open); var all = (await t.Sales()).ToDictionary(x => x.Order);
        s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        foreach (var id in new[] { one, two }) await t.Lie(all[id] with { State = "part", BackCents = 900 }); await t.Lie(all[open] with { State = "back", BackCents = 7 }); Assert.Equal("failed", (await t.Finish(lee, open)).Ok.State); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 1000, "both frozen");
        foreach (var x in all.Values) await t.Lie(x); Say.Yes(await t.Send<Yes>("/staff/till/release", new ReleaseAsk(Guid.NewGuid().ToString(), one, 0, "tester", ["part 499 900"]))); s.KillAll(); await s.Restore();
        var (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var c in new[] { "shop", "a", "b", "till-a", "till-b" }) if (c is not ("a" or "b")) Assert.StartsWith("READY", await s.Start(c));
        var p = await t.Purse(kim); Assert.Equal((500, 500), (p.Coins, p.Frozen)); Assert.Equal(two, (await t.State()).Held.Single().Order); await TillShared.Ready(t); Assert.Equal("failed", (await t.Finish(lee, open)).Ok.State); Assert.Equal("begun", (await t.Sales()).Single(x => x.Order == open).State); await TillShared.Sound(t);
    }
    /// <summary>TILL-2, 12: killed again and again while people buy, spend and give back. What was answered stays true.</summary>
    [Fact] public async Task KilledInTheMiddle()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var (t, s) = (o.T, o.Stack); var people = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray(); var things = new System.Collections.Concurrent.ConcurrentBag<(Guid Who, string Id)>(); var orders = new System.Collections.Concurrent.ConcurrentBag<(Guid Who, string Order)>(); var paid = new System.Collections.Concurrent.ConcurrentBag<string>();
        await t.Mood(new { lost = 0.1, late = 0.05, twice = 0.1 }); using var end = CancellationTokenSource.CreateLinkedTokenSource(Stop); end.CancelAfter(TimeSpan.FromSeconds(40));
        var killer = Task.Run(async () => { for (var i = 0; !end.IsCancellationRequested; i++) { var c = Stack.Tills[i % 2]; await Task.Delay(Random.Shared.Next(200, 1500)); s.Kill(c); Assert.StartsWith("READY", await s.Start(c)); } }, Stop);
        await Task.WhenAll(people.Select(async who =>
        {
            async Task<Said<T>?> Try<T>(Func<Task<Said<T>>> f) { for (var i = 0; i < 60; i++) try { var a = await f(); if (a.Refusal != Refusals.ShopAway) return a; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !Stop.IsCancellationRequested) { await Task.Delay(100); } return null; }
            while (!end.IsCancellationRequested)
            {
                var r = Guid.NewGuid(); var a = await Try(() => t.Buy(who, request: r)); if (a?.Value is { } b) { orders.Add((who, b.Order)); await t.Agree(b.Order); if ((await Try(() => t.Finish(who, b.Order)))?.Value?.State == "paid") paid.Add(b.Order); }
                r = Guid.NewGuid(); if ((await Try(() => t.Spend(who, request: r)))?.Value is { } x) things.Add((who, x.Id)); if (Random.Shared.Next(4) == 0 && a?.Value is { } c) await Try(() => t.GiveBack(who, c.Order));
            }
        }));
        await killer; await t.Mood(new { }); foreach (var (who, id) in orders) _ = (await t.Finish(who, id)).Ok; await TillShared.Until(async () => (await t.State()).Held.Length == 0, "all wishes done", 90);
        var known = (await s.Rows("select id::text as id from till.spending")).Select(x => (string)x["id"]!).ToHashSet(); Assert.All(things, x => Assert.Contains(x.Id, known));
        var states = (await s.Rows("select id::text as id, state from till.orders")).ToDictionary(x => (string)x["id"]!, x => (string)x["state"]!); Assert.All(paid, x => Assert.Contains(states[x], new[] { "paid", "back" }));
        foreach (var x in await t.Sales()) Assert.Equal(x.State switch { "charged" => "paid", "back" => "back", _ => states[x.Order] }, states[x.Order]); Assert.True(paid.Count > 20 && things.Count > 5, $"only {paid.Count} orders and {things.Count} things"); await TillShared.Sound(t);
        TestContext.Current.TestOutputHelper?.WriteLine($"TILL KILLS: {orders.Count} orders, {paid.Count} paid, {things.Count} things, all true afterwards");
    }
    /// <summary>TILL-8, 9: what a person shut stays shut after a restore. A line is missing in the journal: that act goes to staff, the rest of the books opens.</summary>
    [Fact] public async Task ShutStaysShutAndALineIsMissing()
    {
        await using var o = await OwnTill.Make(); var (t, s, kim, lee) = (o.T, o.Stack, Guid.NewGuid(), Guid.NewGuid()); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        await t.Bought(kim); var second = await t.Bought(kim); Say.Yes(await t.Spend(kim, "coat")); Assert.Equal("back", (await t.GiveBack(kim, second)).Ok.State); Say.Yes(await t.Spend(kim)); await t.Bought(lee); Say.Yes(await t.Send<Yes>("/staff/till/sales", new SalesAsk(Guid.NewGuid().ToString(), false, "tester")));
        s.KillAll(); var f = s.TillFile.Path; await File.WriteAllTextAsync(f, string.Concat((await File.ReadAllLinesAsync(f, Stop)).Where(l => !l.Contains("\"back\"")).Select(l => l + "\n")), Stop); await s.Restore(); var (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        Assert.Equal(500, (await t.Purse(lee)).Coins); await Task.Delay(3000, Stop); Say.Is(Refusals.SalesShut, await t.Buy(lee)); var now = await t.State(); Assert.Equal("staff", now.Why); Assert.Contains(now.Strange, x => x.Said.Contains("more than was there"));
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Any(x => x.State == "back"), "the shop's report heals what the file lost"); await TillShared.Sound(t);
    }
    /// <summary>TILL-12: while the journal cannot be written nobody hears yes, and the shop hears of no new order.</summary>
    [Fact] public async Task JournalAway()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (new Shopping(o.Stack) { Patience = 0 }, o.Stack); var kim = Guid.NewGuid(); await o.T.Bought(kim); var r = Guid.NewGuid();
        var f = new FileInfo(s.TillFile.Path) { IsReadOnly = true }; Say.Is(Refusals.JournalAway, await t.Buy(kim, request: r)); Assert.Single(await o.T.Sales()); Say.Is(Refusals.JournalAway, await t.Spend(kim)); f.IsReadOnly = false;
        Say.Yes(await o.T.Buy(kim, request: r)); Assert.Equal(2, (await o.T.Sales()).Length);
    }
}
