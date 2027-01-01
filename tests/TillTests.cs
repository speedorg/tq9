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
    [Fact] public async Task RepeatedReportLeavesPaidRowAlone()
    {
        var id = await T.Bought(Guid.NewGuid()); var sale = (await T.Sales()).Single(x => x.Order == id);
        var report = new ShopOrder(id, sale.State, sale.Cents, sale.BackCents, sale.At);
        await using var db = NpgsqlDataSource.Create(await T.Stack.AdminLine());
        var set = new TillSettings(); var books = new Books(set);
        await new Work(db, TimeProvider.System, new Chance(), set).In(async t =>
        {
            // even an update that sets null to null gives the row a new place
            Task<string?> Row() => t.One<string>("select ctid::text from till.orders where id = @id and ask_at is null", new { id = long.Parse(id) });
            Assert.True(await books.Hear(t, report)); var first = await Row(); Assert.NotNull(first);
            Assert.True(await books.Hear(t, report)); Assert.Equal(first, await Row());
            return 0;
        }, stop: Stop);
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
    /// <summary>TILL-11: a frozen lot is his all the same: it leaves no room for more, whoever gives it.</summary>
    [Fact] public async Task HeldCoinsCountForTheLimit()
    {
        var kim = Guid.NewGuid(); var first = await T.Bought(kim, "big", 4999); for (var i = 0; i < 6; i++) await T.Bought(kim, "big", 4999);
        await T.Bank(first, 100, "support"); await TillShared.Until(async () => (await T.Purse(kim)) is { Coins: 39_000, Frozen: 6500 }, "one is frozen");
        Say.Is(Refusals.PurseFull, await T.Buy(kim, "big", 4999)); Task<Said<OrderAnswer>> Gift(long coins) => T.Send<OrderAnswer>("/staff/till/gift", new GiftAsk(Guid.NewGuid().ToString(), kim.ToString(), coins, "tester", "sorry"));
        Say.Is(Refusals.PurseFull, await Gift(4501)); Say.Yes(await Gift(4500)); Say.Is(Refusals.PurseFull, await T.Buy(kim)); await TillShared.Sound(T);
    }
    [Fact] public async Task ShopSaysSomethingElse()
    {
        var kim = Guid.NewGuid(); var o = (await T.Buy(kim)).Ok.Order; await T.Lie(new(o, "", "small", "charged", 1, 0, 0, true, default)); Assert.Equal("failed", (await T.Finish(kim, o)).Ok.State); Assert.Equal(0, (await T.Purse(kim)).Coins);
        await T.Lie(new("9223372036854775806", "", "small", "charged", 499, 0, 0, true, default)); await T.Lie(new("rubbish", "", "small", "charged", 499, 0, 0, true, default));
        await TillShared.Until(async () => (await T.State()).Strange.Select(x => x.Order).Intersect([o, "9223372036854775806", "rubbish"]).Count() == 3, "staff see all three");
    }
    [Fact] public async Task UnknownStateAfterTheEndIsKept()
    {
        var kim = Guid.NewGuid(); var id = (await T.Buy(kim)).Ok.Order;
        var begun = (await T.Sales()).Single(x => x.Order == id);
        foreach (var state in new[] { "failed", "unknown" }) { await T.Lie(begun with { State = state }); Assert.Equal("failed", (await T.Finish(kim, id)).Ok.State); }
        await T.Lie(begun with { State = "charged", Agreed = true });
        Assert.Equal("paid", (await T.Finish(kim, id)).Ok.State);
        var p = await T.Purse(kim); Assert.Equal((0, 500), (p.Coins, p.Frozen));
    }
    [Fact] public async Task UnknownStateEndsAnOpenOrder()
    {
        var kim = Guid.NewGuid(); var id = (await T.Buy(kim)).Ok.Order;
        var begun = (await T.Sales()).Single(x => x.Order == id);
        await T.Lie(begun with { State = "unknown" });
        Assert.Equal("failed", (await T.Finish(kim, id)).Ok.State);
        Assert.Contains((await T.State()).Strange, x => x.Order == id && x.Said.Contains("unknown"));

        await T.Lie(begun with { Agreed = true });
        Assert.Equal("failed", (await T.Finish(kim, id)).Ok.State);
        Assert.Equal("begun", (await T.Sales()).Single(x => x.Order == id).State);
        Assert.Equal(0, (await T.Purse(kim)).Coins);

        await T.Lie(begun with { State = "charged", Agreed = true });
        for (var i = 0; i < 2; i++) Assert.Equal("paid", (await T.Finish(kim, id)).Ok.State);
        var p = await T.Purse(kim); Assert.Equal((0, 500), (p.Coins, p.Frozen));
        Say.Yes(await T.Send<Yes>("/staff/till/release", new ReleaseAsk(Guid.NewGuid().ToString(), id, 0, "tester", ["unknown 499 0"])));
        Assert.Equal(500, (await T.Purse(kim)).Coins);
    }
}

public sealed class TillSpend(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    [Fact] public async Task PurseShowsOneMoment()
    {
        var kim = Guid.NewGuid(); await T.Bought(kim);
        await using var db = NpgsqlDataSource.Create(await s.Stack.AdminLine());
        var set = new TillSettings(); var work = new Work(db, TimeProvider.System, new Chance(), set);
        var read = await work.In(async t =>
        {
            // the purchase counts after the purse has read the coins and before it can read the things
            await t.Do("lock table till.spending in access exclusive mode");
            await new Books(set).Spend(t, kim, Guid.NewGuid(), "hat", 300);
            var reading = new Shopping(s.Stack) { Patience = 0 }.Purse(kim);
            await TillShared.Until(() => s.Stack.Ask<bool>("select exists (select from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock' and query like 'select id, sku, coins, made from till.spending%')"), "purse waiting for things", 5);
            return reading;
        });
        var before = await read; Assert.Equal(500, before.Coins); Assert.Empty(before.Things);
        var after = await T.Purse(kim); Assert.Equal(200, after.Coins); Assert.Equal("hat", Assert.Single(after.Things).Thing);
    }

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
    Task<Said<OrderAnswer>> Gives(GiftAsk a) => T.Send<OrderAnswer>("/staff/till/gift", a);
    /// <summary>The older lot is the one he paid for: his money stays refundable.</summary>
    [Fact] public async Task GiftBeforeBought()
    {
        var kim = Guid.NewGuid(); var o = await T.Bought(kim); Say.Yes(await Gives(new(Guid.NewGuid().ToString(), kim.ToString(), 400, "tester", "sorry")));
        Assert.Equal(new(0, 300, 0), (await T.Spend(kim)).Ok.From);
        Assert.Equal("back", (await T.GiveBack(kim, o)).Ok.State);
        var p = await T.Purse(kim); Assert.Equal(100, p.Coins); Assert.Single(p.Things); await TillShared.Sound(T);
    }
    /// <summary>The found lot is the youngest, and all the same it goes first.</summary>
    [Fact] public async Task FoundBeforeGift()
    {
        var kim = Guid.NewGuid(); await T.Bought(kim); var lots = new List<string>();
        foreach (var coins in new[] { 250, 100 }) lots.Add((await Gives(new(Guid.NewGuid().ToString(), kim.ToString(), coins, "tester", "sorry"))).Ok.Order);
        await T.Stack.Sql($"update till.lot set found = true where id = {lots[1]}"); await T.Stack.Sql($"insert into till.found (account, day, reason, coins, lot) values ('{kim}', now()::date, 'visit', 100, {lots[1]})");
        Assert.Equal(new(100, 200, 0), (await T.Spend(kim)).Ok.From); Assert.Equal(new(0, 50, 250), (await T.Spend(kim)).Ok.From);
        Assert.Equal(250, (await T.Purse(kim)).Coins); await TillShared.Sound(T);
    }
    [Fact] public async Task GiftWithOtherContent()
    {
        var kim = Guid.NewGuid(); var a = new GiftAsk(Guid.NewGuid().ToString(), kim.ToString(), 400, "tester", "sorry"); Say.Yes(await Gives(a));
        foreach (var other in new[] { a with { Coins = 401 }, a with { By = "lee" }, a with { Reason = "prize" } }) Say.Is(Refusals.BadRequest, await Gives(other));
        Assert.Equal((await Gives(a)).Ok.Order, (await Gives(a)).Ok.Order); Assert.Equal(400, (await T.Purse(kim)).Coins);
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
