using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;
using Online.Till;

namespace Online.Tests;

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
    [Theory, InlineData("bank"), InlineData(null)] public async Task BankWasFaster(string? why)
    {
        await using var o = await OwnTill.Make(new() { ["ReportSeconds"] = "60" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Bank(id, why: why);
        Assert.Equal("back", (await t.GiveBack(kim, id)).Ok.State); Assert.Equal(1, (await t.Sales()).Single().Paybacks); Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); await TillShared.Sound(t);        // that he wished it too is no word of the shop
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
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "15" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var was = (await t.Sales()).Single();
        await WhilePayingBack(t, kim, id, () => t.Lie(was with { Cents = 999 }));
        Assert.Contains((await t.State()).Strange, x => x.Order == id);
        await t.Lie(was); await t.Mood(new { }); await t.MoveClock(TimeSpan.FromMinutes(2));
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the wish goes on"); await TillShared.Sound(t);
    }
    /// <summary>TILL-7: staff ask once more while the shop still thinks about his own wish: its no to the first ends the second not.</summary>
    [Fact] public async Task LateNoEndsNoNewerWish()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "15" }); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim);
        await WhilePayingBack(t, kim, id, async () => Say.Yes(await t.Send<Yes>("/staff/till/give-back", new StaffOrderAsk(Guid.NewGuid().ToString(), id, "tester"))));
        await t.Mood(new { }); await t.MoveClock(TimeSpan.FromMinutes(2));
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "the wish of staff goes on"); await TillShared.Sound(t);
    }
    static async Task WhilePayingBack(Shopping t, Guid kim, string id, Func<Task> meanwhile)
    {
        await t.Mood(new { denies = true, pausePayBack = true });
        var ask = t.GiveBack(kim, id);
        await t.PayBackArrived();
        try { await meanwhile(); Assert.False(ask.IsCompleted); }
        finally { await t.ReleasePayBack(); }
        Assert.Equal("paid", (await ask).Ok.State);
        Assert.Equal(500, (await t.Purse(kim)).Frozen);
        Assert.Equal("wish", Assert.Single((await t.State()).Held).Hold);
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
    /// <summary>TILL-9: only the shop's report falls silent, the checks go on. 36 hours after it was last read to its end nothing is sold and nobody is charged.</summary>
    [Fact] public async Task SilentReportEndsTheSales()
    {
        await using var o = await OwnTill.Make(new() { ["CheckSeconds"] = "1" }); var t = o.T; var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); await t.Mood(new { down = 1.0, only = "report" }); await Task.Delay(3000, Stop);      // one that was on its way is over
        await Checked(o, TimeSpan.FromHours(20)); var id = (await t.Buy(kim)).Ok.Order; await t.Agree(id);
        await Checked(o, TimeSpan.FromHours(17)); Say.Is(Refusals.SalesShut, await t.Buy(lee)); Say.Is(Refusals.SalesShut, await t.Finish(kim, id)); Assert.Equal("begun", (await t.Sales()).Single().State);
        await t.Mood(new { }); await TillShared.Until(async () => (await t.Buy(lee)).No == null, "open again"); Assert.Equal("paid", (await t.Finish(kim, id)).Ok.State); await TillShared.Sound(t);
    }
    /// <summary>So much later, and the books were looked at since.</summary>
    static async Task Checked(OwnTill o, TimeSpan later) { await o.T.MoveClock(later); var now = o.Stack.Now.UtcDateTime; await TillShared.Until(async () => await o.Stack.Ask<DateTime>("select checked from till.sales") > now, "the books are checked"); }
    /// <summary>How often a check of this copy ran into a limit.</summary>
    static int TooLong(Stack s, string copy) { using var r = new StreamReader(new FileStream(s.Log(copy), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return r.ReadToEnd().Split('\n').Count(l => l.Contains("check: 55P03")); }
    /// <summary>TILL-9: the books are wrong, and that cannot be written down for a moment: no pause for that, the sales shut as soon as it can.</summary>
    [Fact] public async Task WrongBooksAreNotPutOff()
    {
        await using var o = await OwnTill.Make(new() { ["CheckSeconds"] = "1" }); var t = o.T; await t.Bought(Guid.NewGuid()); await using var x = new NpgsqlConnection(await o.Stack.AdminLine()); await x.OpenAsync(Stop); await using var held = await x.BeginTransactionAsync(Stop);
        await using (var q = new NpgsqlCommand("select from till.sales for update", x, held)) await q.ExecuteNonQueryAsync(Stop);
        await o.Stack.Sql("update till.lot set free = free - 1"); await TillShared.Until(() => Task.FromResult(Stack.Tills.All(copy => TooLong(o.Stack, copy) > 0)), "both could not write it down"); await held.RollbackAsync(Stop);
        await TillShared.Until(async () => (await t.State()) is { SalesUntil: null, Why: { } w } && w.StartsWith("books: lot"), "shut", 15);
    }
    /// <summary>TILL-9: a check that runs into its time limit is no reason to ask again each second: one copy at a time, and each waits longer after each time.</summary>
    [Fact] public async Task CheckThatTakesTooLong()
    {
        await using var o = await OwnTill.Make(new() { ["CheckSeconds"] = "1" }); var t = o.T; await using var x = new NpgsqlConnection(await o.Stack.AdminLine()); await x.OpenAsync(Stop); await using var held = await x.BeginTransactionAsync(Stop);
        await using (var q = new NpgsqlCommand("lock table till.part", x, held)) await q.ExecuteNonQueryAsync(Stop);
        int Tries() => Stack.Tills.Sum(copy => TooLong(o.Stack, copy));
        async Task Tried(int times)
        {
            async Task Look() { Assert.True(await o.Stack.Ask<long>("select count(*) from pg_stat_activity where datname = current_database() and pid <> pg_backend_pid() and state = 'active' and query like '%does not add up%'") < 2, "both copies check at once"); await Task.Delay(200, Stop); }
            for (var i = 0; i < 150 && Tries() < times; i++) await Look();
            for (var i = 0; i < 25; i++) await Look();                  // and no further one comes
            Assert.Equal(times, Tries());
        }
        await Tried(2); await t.MoveClock(TimeSpan.FromSeconds(61)); await Tried(4);          // each copy once, and once more after a minute
        await t.MoveClock(TimeSpan.FromSeconds(61)); await Tried(4); await t.MoveClock(TimeSpan.FromSeconds(61)); await Tried(6);      // then after two
        await held.RollbackAsync(Stop); await Checked(o, TimeSpan.FromMinutes(5)); Say.Yes(await t.Buy(Guid.NewGuid())); await TillShared.Sound(t);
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
