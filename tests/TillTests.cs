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
    /// <summary>Selling, by the clock of now: after the clock was moved the old moment still stands there.</summary>
    public static async Task Ready(Shopping t) { for (var i = 0; i < 100; i++) { if ((await t.State()).SalesUntil > t.Stack.Now) return; await Task.Delay(100); } Assert.Fail("the sales stay shut"); }
    public static async Task Until(Func<Task<bool>> so, string what, int seconds = 30) { for (var i = 0; i < seconds * 5; i++) { if (await so()) return; await Task.Delay(200); } Assert.Fail("did not come true: " + what); }
    /// <summary>Acts in the books that the journal does not have yet. What nobody asked for (the bank, the shop's report, a time that is up) gets there up to a second after its commit.</summary>
    public static Task<long> Unwritten(Stack s) => s.Ask<long>("select count(*) from till.journal where not written");
    /// <summary>Before a kill, when a test wants the same books back from the journal alone.</summary>
    public static Task Written(Stack s) => Until(async () => await Unwritten(s) == 0, "the journal has it");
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
        var p = await T.Purse(kim); Assert.Equal(500, p.Coins); Assert.Equal("paid", Assert.Single(p.Orders).State); Say.Is(Refusals.BadRequest, await T.Buy(kim, 1200, 1200, request)); await TillShared.Sound(T);
    }
    [Fact] public async Task NothingWithoutHisYes()
    {
        var kim = Guid.NewGuid(); var a = (await T.Buy(kim)).Ok; Assert.Equal("asked", (await T.Finish(kim, a.Order)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
        await T.Refuse(a.Order); Assert.Equal("failed", (await T.Finish(kim, a.Order)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
    }
    [Fact] public async Task PriceHeSaw()
    {
        var kim = Guid.NewGuid(); Say.Is(Refusals.PriceChanged, await T.Buy(kim, cents: 498)); Say.Is(Refusals.PriceChanged, await T.Buy(kim, cents: long.MaxValue)); Say.Is(Refusals.PriceChanged, await T.Buy(kim, 500, 500, currency: "USD"));
        await T.Bought(kim); Say.Is(Refusals.PriceChanged, await T.Spend(kim, "hat", 299)); Say.Is(Refusals.PriceChanged, await T.Spend(kim, "hat", long.MinValue)); Say.Is(Refusals.NoSuchWare, await T.Spend(kim, "nothing")); Assert.Equal(500, (await T.Purse(kim)).Coins);
    }
    [Fact] public async Task PurseHasALimit()
    {
        var kim = Guid.NewGuid(); for (var i = 0; i < 7; i++) await T.Bought(kim, 6500, 6500);
        var open = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => T.Buy(kim, 500, 500))); Assert.Equal(5, open.Count(a => a.No == null)); Assert.All(open.Where(a => a.No != null), a => Assert.Equal(Refusals.TooMany, a.Refusal));
        var lee = Guid.NewGuid(); for (var i = 0; i < 7; i++) await T.Bought(lee, 6500, 6500);
        Say.Is(Refusals.PurseFull, await T.Buy(lee, 6500, 6500)); Assert.Equal(45_500, (await T.Purse(lee)).Coins);
    }
    /// <summary>TILL-11: a frozen lot is his all the same: it leaves no room for more, whoever gives it.</summary>
    [Fact] public async Task HeldCoinsCountForTheLimit()
    {
        var kim = Guid.NewGuid(); var first = await T.Bought(kim, 6500, 6500); for (var i = 0; i < 6; i++) await T.Bought(kim, 6500, 6500);
        await T.Bank(first, 100, "support"); await TillShared.Until(async () => (await T.Purse(kim)) is { Coins: 39_000, Frozen: 6500 }, "one is frozen");
        Say.Is(Refusals.PurseFull, await T.Buy(kim, 5000, 5000)); Task<Said<OrderAnswer>> Gift(long coins) => T.Gift(kim, coins);
        Say.Is(Refusals.PurseFull, await Gift(4501)); Say.Yes(await Gift(4500)); Say.Is(Refusals.PurseFull, await T.Buy(kim, 100, 100));
        var lee = Guid.NewGuid(); var hat = (await T.Open(kim, [lee])).Ok; Assert.Equal((43_350, 150), ((await T.Purse(kim)).Coins, (await T.Purse(kim)).Held)); Say.Is(Refusals.PurseFull, await Gift(1)); Say.Is(Refusals.PurseFull, await T.Buy(kim, 100, 100)); Say.Yes(await T.Close(kim, hat.Id)); await TillShared.Sound(T);        // nor does what lies in an open common purchase
    }
    /// <summary>TILL-11: the copy is older than the giving up, and that stands in no journal: the order is asked about again, and is as late as it was.</summary>
    /// <remarks>Given up after a day, or refused at once: both lie in the journal.</remarks>
    [Theory, InlineData(true), InlineData(false)] public async Task OldAfterARestore(bool day)
    {
        await using var o = await OwnTill.Make(new() { ["MostCoins"] = "1000" }); var t = o.T; var kim = Guid.NewGuid(); var late = (await t.Buy(kim)).Ok.Order; t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        if (day) await t.MoveClock(TimeSpan.FromHours(25)); else await t.Refuse(late); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "failed", "given up"); await t.Bought(kim); await t.Bought(kim);
        await t.Lie((await t.Sales()).Single(x => x.Order == late) with { State = "charged" }); t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); }
        Assert.Equal("failed", await t.Stack.Ask<string>($"select state from till.orders where id = {late}")); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l);
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single(x => x.Order == late).State == "back", "it went back", 90); Assert.Equal("back:" + late, Assert.Single((await t.Purse(kim)).Waits!).No); Assert.Equal((1000, 0), ((await t.Purse(kim)).Coins, (await t.Purse(kim)).Frozen)); await TillShared.Sound(t);
    }
    /// <summary>TILL-11: given up after a day, and the shop charged it all the same when there is no room for it any more: it is his, frozen at once, and goes back by itself. A restore in the middle changes nothing.</summary>
    [Fact] public async Task ChargedTooLateGoesBack()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var t = o.T; var kim = Guid.NewGuid(); var late = (await t.Buy(kim, 6500, 6500)).Ok.Order; await t.MoveClock(TimeSpan.FromHours(25)); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "failed", "given up");
        for (var i = 0; i < 7; i++) await t.Bought(kim, 6500, 6500); t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        await t.Mood(new { never = 1.0, only = "pay-back" }); await t.Lie((await t.Sales()).Single(x => x.Order == late) with { State = "charged" }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single(x => x.Order == late).State == "paid", "it counts");
        async Task Waits() { var p = await t.Purse(kim); Assert.Equal((45_500, 6500), (p.Coins, p.Frozen)); var h = Assert.Single((await t.State()).Held); Assert.Equal((late, "wish", "over-limit"), (h.Order, h.Hold, h.Why)); } await Waits();
        t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); }
        Assert.Equal("6500 wish over-limit", await t.Stack.Ask<string>($"select free || ' ' || hold || ' ' || hold_why from till.lot where id = {late}"));       // the shop, started anew, has a good day again
        foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single(x => x.Order == late).State == "back", "it went back");
        Assert.Equal((45_500, 0), ((await t.Purse(kim)).Coins, (await t.Purse(kim)).Frozen)); Assert.Equal(1, (await t.Sales()).Single(x => x.Order == late).Paybacks); await TillShared.Sound(t);
    }
    [Fact] public async Task ShopSaysSomethingElse()
    {
        var kim = Guid.NewGuid(); var o = (await T.Buy(kim)).Ok.Order; await T.Lie(new(o, "", "", "charged", 1, 0, 0, true, default)); Assert.Equal("failed", (await T.Finish(kim, o)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
        await T.Lie(new("9223372036854775806", "", "", "charged", 500, 0, 0, true, default)); await T.Lie(new("rubbish", "", "", "charged", 500, 0, 0, true, default));
        await TillShared.Until(async () => (await T.State()).Strange.Select(x => x.Order).Intersect([o, "9223372036854775806", "rubbish"]).Count() == 3, "staff see all three");
    }
}

public sealed class TillSpend(TillShared s) : IClassFixture<TillShared>
{
    /// <summary>He pays while his purse is being read, between his coins and his things: the answer shows him before or after it, never his coins and beside them what he paid with them.</summary>
    [Fact] public async Task PurseIsOnePicture()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var kim = Guid.NewGuid(); await t.Bought(kim); var was = (await t.Purse(kim)).Coins; Task<PurseAnswer> read;
        await using (var c = new Npgsql.NpgsqlConnection(await s.AdminLine()))
        {
            await c.OpenAsync(TestContext.Current.CancellationToken); await using var x = await c.BeginTransactionAsync(TestContext.Current.CancellationToken);
            await using (var q = new Npgsql.NpgsqlCommand("lock table till.out in access exclusive mode", c, x)) await q.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);          // read with the things, after the coins
            read = t.Purse(kim); await TillShared.Until(async () => await s.Ask<long>("select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock' and query like 'select l.looks, s.id%'") > 0, "the purse waits before his things");
            Say.Yes(await t.Spend(kim)); await x.CommitAsync(TestContext.Current.CancellationToken);
        }
        var seen = await read; Assert.Equal(was, seen.Coins + seen.Things.Sum(y => y.Coins)); var now = await t.Purse(kim); Assert.Equal(was, now.Coins + Assert.Single(now.Things).Coins);
    }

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
        foreach (var sql in new[] { "select * from door.account", "select * from shell.journal", "delete from till.journal", "update till.journal set body = '{}'", "update till.part set coins = 1", "delete from till.orders", "update till.price set amount = 1", "insert into till.thing values ('x', 1, true)", "create table till.x (i int)" })
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => Pg.Sql(till, sql))).SqlState);
        foreach (var sql in new[] { "select * from till.lot", "update till.lot set free = 1", "insert into till.purse values (gen_random_uuid())" }) Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => Pg.Sql(door, sql))).SqlState);
    }
    [Fact] public async Task GiftBeforeBought()                                                                       // the older lot is the bought one: his money stays refundable
    {
        var kim = Guid.NewGuid(); var o = await T.Bought(kim); Say.Yes(await T.Gift(kim, 400));
        Assert.Equal(new(0, 300, 0), (await T.Spend(kim)).Ok.From); Say.Yes(await T.GiveBack(kim, o)); await TillShared.Until(async () => (await T.Purse(kim)).Orders.Single().State == "back", "the money went back");
        var p = await T.Purse(kim); Assert.Equal(100, p.Coins); Assert.Single(p.Things); await TillShared.Sound(T);
    }
    /// <summary>TILL-6: found coins go first, then gifts, then his money, also when his money is the oldest.</summary>
    [Fact] public async Task FoundBeforeBought()
    {
        var kim = Guid.NewGuid(); await T.Bought(kim); Say.Yes(await T.Gift(kim, 250)); Say.Yes(await T.Found(kim, TillFound.Visit(0), 100));
        // the gift is older and not used up: only so the order of the two can be seen
        Assert.Equal(new(100, 200, 0), (await T.Spend(kim)).Ok.From); Assert.Equal(new(0, 50, 250), (await T.Spend(kim)).Ok.From); Assert.Equal(250, (await T.Purse(kim)).Coins); await TillShared.Sound(T);
    }
    [Fact] public async Task GiftWithOtherContent()
    {
        var kim = Guid.NewGuid(); var a = new GiftAsk(Guid.NewGuid().ToString(), kim.ToString(), 400, "tester", "sorry"); Say.Yes(await T.Gift(a));
        foreach (var other in new[] { a with { Coins = 401 }, a with { By = "lee" }, a with { Reason = "prize" } }) Say.Is(Refusals.BadRequest, await T.Gift(other));
        Assert.Equal(400, (await T.Purse(kim)).Coins);
    }
    [Fact] public async Task Gift()
    {
        var kim = Guid.NewGuid(); var r = Guid.NewGuid().ToString(); GiftAsk Of(long coins) => new(r, kim.ToString(), coins, "tester", "sorry");
        foreach (var bad in new[] { 0, -5, 1_000_001, long.MaxValue }) Say.Is(Refusals.BadRequest, await T.Gift(Of(bad))); Say.Is(Refusals.PurseFull, await T.Gift(Of(50_001)));
        Assert.Equal((await T.Gift(Of(400))).Ok.Order, (await T.Gift(Of(400))).Ok.Order); Assert.Equal(400, (await T.Purse(kim)).Coins); Say.Yes(await T.Spend(kim)); await TillShared.Sound(T);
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
    /// <summary>TILL-25: beside every order until when, and what ends with it.</summary>
    [Fact] public async Task HeSeesWhatEnds()
    {
        var kim = Guid.NewGuid(); var one = await T.Bought(kim); var two = await T.Bought(kim); var open = (await T.Buy(kim)).Ok.Order; var coat = (await T.Spend(kim, "coat")).Ok.Id; var pin = (await T.Spend(kim, "pin")).Ok.Id;
        async Task<PurseOrder> Of(string order) => (await T.Purse(kim)).Orders.Single(o => o.Order == order); var a = await Of(one); Assert.Equal([coat], a.Ends!); Assert.Equal(a.Made.AddDays(14), a.Until); Assert.Equal(new[] { coat, pin }.Order(), (await Of(two)).Ends!.Order());
        Assert.Null((await Of(open)).Until); Assert.Empty((await Of(open)).Ends!); await T.Bank(two, 100, "support"); await TillShared.Until(async () => (await Of(two)).Hold == "staff", "it is frozen"); Assert.Null((await Of(two)).Until); Assert.NotNull((await Of(one)).Until);
        await using var o = await OwnTill.Make(new() { ["WishDays"] = "1" }); var late = await o.T.Bought(kim); await o.T.MoveClock(TimeSpan.FromHours(25)); Assert.Null((await o.T.Purse(kim)).Orders.Single().Until); Say.Is(Refusals.TooLate, await o.T.GiveBack(kim, late));
        await o.T.Mood(new { denies = true }); var no = await o.T.Bought(kim); Assert.NotNull((await o.T.Purse(kim)).Orders.Single(x => x.Order == no).Until); _ = (await o.T.GiveBack(kim, no)).Ok; Assert.Null((await o.T.Purse(kim)).Orders.Single(x => x.Order == no).Until);
    }
    [Fact] public async Task ListHasChanged()
    {
        var kim = Guid.NewGuid(); var one = await T.Bought(kim); var hat = (await T.Spend(kim)).Ok.Id; var pin = (await T.Spend(kim, "pin")).Ok.Id;
        foreach (var other in new string[]?[] { null, [], [hat], [pin], [hat, hat], [hat, pin, pin], [hat, pin, Guid.NewGuid().ToString()], [hat, "x"] }) Say.Is(Refusals.LookAgain, await T.GiveBack(kim, one, other));
        var p = await T.Purse(kim); Assert.Equal((0L, 2), (p.Frozen, p.Things.Length)); Assert.Equal(0, (await T.Sales()).Single(s => s.Order == one).Paybacks);
        Assert.Equal("back", (await T.GiveBack(kim, one, [pin, hat])).Ok.State); Assert.Empty((await T.Purse(kim)).Things); Assert.Equal("back", (await T.GiveBack(kim, one, [pin, hat])).Ok.State); await TillShared.Sound(T);      // the same yes, sent once more
    }
    /// <summary>Number, time and sum; the same again however often he asks, also while it still runs and after a restore. The journal says who wished it and why it went back.</summary>
    [Fact] public async Task Receipt()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var one = await t.Bought(kim); var hat = (await t.Spend(kim)).Ok.Id; await t.Mood(new { never = 1.0, only = "pay-back" }); var waits = (await t.GiveBack(kim, one, [hat])).Ok; Assert.Equal(("paid", null), (waits.State, waits.Receipt)); await t.Mood(new { });
        await TillShared.Until(async () => (await t.GiveBack(kim, one, [hat])).Ok.State == "back", "it went back", 90); var r = (await t.GiveBack(kim, one, [hat])).Ok.Receipt!; Assert.Equal((one, 500L, "EUR"), (r.Order, r.Cents, r.Currency)); Assert.InRange(r.At, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(r, (await t.Purse(kim)).Orders.Single().Receipt); Assert.Equal(1, await t.Stack.Ask<long>($"select count(*) from till.journal where kind = 'hold' and body::text like '%{hat}%'")); Assert.Equal(1, await t.Stack.Ask<long>("select count(*) from till.journal where kind = 'back' and body::text like '%asked%'"));
        t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l);
        Assert.Equal(r, (await t.GiveBack(kim, one, [hat])).Ok.Receipt); await TillShared.Sound(t);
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
        var odd = good with { State = "part", BackCents = 900 }; await t.Lie(odd); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "money may be back: frozen"); Assert.Equal((0, "odd-word"), ((await t.State()).Held.Single().BackCents, (await t.State()).Held.Single().Why)); Say.Is(Refusals.Frozen, await Free(id, "part 500 900"));
        await t.Lie(good); await t.Mood(new { denies = true }); Say.Yes(await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), id, "tester"))); await TillShared.Until(async () => (await t.State()).Held.Single() is { Hold: "staff", Why: "odd-word" }, "the no frees nothing"); await t.Mood(new { });
        Say.Is(Refusals.AmountChanged, await Free(id)); Assert.Equal(["part 500 900"], (await t.State()).Held.Single().Doubts); Say.Yes(await Free(id, "part 500 900")); await t.Lie(odd); await Task.Delay(3000, TestContext.Current.CancellationToken); Assert.Equal(500, (await t.Purse(kim)).Coins);       // this very word was judged
        await t.Lie(good with { State = "failed", BackCents = 500 }); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "another word"); await t.Lie(good); Say.Yes(await Free(id, "failed 500 500"));
        await t.Lie(good with { State = new string('x', 5000) }); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "a word nobody knows about paid coins"); await t.Lie(good); var no = await Free(id); Say.Is(Refusals.AmountChanged, no); Say.Yes(await Free(id, no.No!.Which!)); await t.Lie(odd); await Task.Delay(3000, TestContext.Current.CancellationToken); Assert.Equal(500, (await t.Purse(kim)).Coins); await t.Lie(good); await t.Bank(id, 200); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "a real part is noticed");
        var lee = Guid.NewGuid(); var p = (await t.Buy(lee)).Ok.Order; await t.Agree(p); var was = (await t.Sales()).Single(x => x.Order == p); await t.Lie(was with { State = "refunded", BackCents = 500 }); Assert.Equal("failed", (await t.Finish(lee, p)).Ok.State);
        await t.Lie(was with { State = "charged", BackCents = 0 }); await TillShared.Until(async () => (await t.Finish(lee, p)).Value?.State == "paid", "paid all the same"); Assert.Equal((0, 500), ((await t.Purse(lee)).Coins, (await t.Purse(lee)).Frozen)); await TillShared.Sound(t);
    }
    [Fact] public async Task TwentyAskAtOnce()
    {
        var kim = Guid.NewGuid(); var o = await T.Bought(kim); Say.Yes(await T.Spend(kim)); await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => T.GiveBack(kim, o)));
        await TillShared.Until(async () => (await T.Purse(kim)).Orders.Single().State == "back", "given back"); Assert.Equal(1, (await T.Sales()).Single(x => x.Order == o).Paybacks); Assert.Empty((await T.Purse(kim)).Things); await TillShared.Sound(T);
    }
}

/// <summary>TILL-20: coins that nobody paid for.</summary>
public sealed class TillFound
{
    internal static string Visit(int daysAgo) => $"visit:{DateTime.UtcNow.AddDays(-daysAgo):yyyy-MM-dd}";
    [Fact] public async Task OneDayOnce()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var lee = Guid.NewGuid(); var day = Visit(0); t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var lot = Assert.Single((await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => t.Found(kim, day)))).Select(a => a.Ok.Order).Distinct()); Assert.Equal(10, (await t.Purse(kim)).Coins);
        Say.Is(Refusals.BadRequest, await t.Found(kim, day, 11)); Say.Yes(await t.Found(lee, day)); Assert.NotEqual(lot, (await t.Found(lee, day)).Ok.Order);
        t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l);
        Assert.Equal(lot, (await t.Found(kim, day)).Ok.Order); Assert.Equal(10, (await t.Purse(kim)).Coins); Say.Is(Refusals.LimitReached, await t.Found(kim, day.Replace("visit", "party"))); await TillShared.Sound(t);
    }
    /// <summary>The till counts for itself: whoever has the key of the door gets one lot a day and 300 coins a month out of it, and no days that are long gone or not yet there.</summary>
    [Fact] public async Task LimitHolds()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var end = DateTime.UtcNow.Day;              // the last days of the month before
        foreach (var i in new[] { 0, 1 }) Say.Yes(await t.Found(kim, Visit(end + i), 140)); Say.Is(Refusals.LimitReached, await t.Found(kim, Visit(end + 2), 21)); Say.Is(Refusals.LimitReached, await t.Found(kim, Visit(end).Replace("visit", "party"), 1));
        Say.Yes(await t.Found(kim, Visit(end + 2), 20)); Say.Yes(await t.Found(kim, Visit(0), 300)); Assert.Equal(600, (await t.Purse(kim)).Coins);
        var lee = Guid.NewGuid(); foreach (var bad in new[] { Visit(-2), Visit(40), "visit", "visit:2026-02-30", "Visit:" + Visit(0)[6..], "", Visit(0) + "x" }) Say.Is(Refusals.BadRequest, await t.Found(lee, bad)); foreach (var bad in new[] { 0, -1 }) Say.Is(Refusals.BadRequest, await t.Found(lee, Visit(0), bad));
        foreach (var much in new[] { 301, long.MaxValue }) Say.Is(Refusals.LimitReached, await t.Found(lee, Visit(0), much)); Say.Yes(await t.Gift(lee, 49_995)); Say.Is(Refusals.PurseFull, await t.Found(lee, Visit(0))); await TillShared.Sound(t);
    }
}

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
    [Fact] public async Task OnlyWhatHeDidNotDo()
    {
        var kim = Guid.NewGuid(); var own = await T.Bought(kim); Assert.Equal("back", (await T.GiveBack(kim, own)).Ok.State); Assert.Empty((await T.Purse(kim)).Waits!);
        var bank = await T.Bought(kim); var hat = (await T.Spend(kim)).Ok.Id; await T.Bank(bank, why: "support"); await TillShared.Until(async () => (await T.Purse(kim)).Waits!.Length == 1, "it stands in his list");
        var w = (await T.Purse(kim)).Waits!.Single(); Assert.Equal(("back:" + bank, "back", 500L), (w.No, w.Why, w.Coins)); Assert.Equal("hat", Assert.Single(w.Ended)); Assert.NotEmpty(hat);
        var lee = Guid.NewGuid(); var staff = await T.Bought(lee); Say.Yes(await T.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), staff, "tester"))); await TillShared.Until(async () => (await T.Purse(lee)).Waits is [{ Why: "back", Ended: [] }], "staff gave it back");
        // a common purchase that somebody else closed; not the one he closed himself, and not one in which nothing of his lay
        var (ann, joe) = (Guid.NewGuid(), Guid.NewGuid()); foreach (var g in new[] { ann, joe }) { Say.Yes(await T.Seen(g, "gift:" + (await T.Gift(g, 300)).Ok.Order)); } var id = (await T.Open(ann, [joe, kim])).Ok.Id; var his = (await T.Join(joe, id)).Ok.Share; Say.Yes(await T.Close(ann, id));
        Assert.Empty((await T.Purse(ann)).Waits!); Assert.Equal(("share:" + his, "share", 100L), (await T.Purse(joe)).Waits!.Select(x => (x.No, x.Why, x.Coins)).Single()); Assert.Single((await T.Purse(kim)).Waits!); await TillShared.Sound(T);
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
