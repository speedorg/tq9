using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-15: the shop's own report is read to its real end, however short its pages are.</summary>
public sealed class TillReport
{
    static Shopping.Sale Row(string order, DateTimeOffset at) => new(order, "", "", "charged", 500, 0, 0, true, at);

    [Theory, InlineData(1), InlineData(3)] public async Task ShortPagesHideNothing(int rows)
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var ids = new List<string>(); for (var i = 0; i < 6; i++) ids.Add(await t.Bought(kim));
        await t.Lie(Row("4712", default) with { Pack = "torn" }); await t.Mood(new { rows }); await t.Bank(ids[5]);
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single(x => x.Order == ids[5]).State == "back", "the last line is heard"); await TillShared.Sound(t);
    }
    /// <summary>After a restore the sales open when everything was heard, and not after the first page. If one moment holds more than the shop shows, they stay shut until a person opens them: also when that moment lies days back, when an earlier page was longer, and when a line without a time stands in the way.</summary>
    [Theory, InlineData("short"), InlineData("endOfTime"), InlineData("tied"), InlineData("tiedDaysAgo"), InlineData("longPageFirst"), InlineData("noTime")] public async Task SalesWaitForTheRealEnd(string how)
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var kim = Guid.NewGuid(); var ids = new List<string>(); for (var i = 0; i < 6; i++) ids.Add(await t.Bought(kim));
        // the copy knows that the report was read until now: so a later reading begins behind a moment that lies days back, if it forgets it
        await TillShared.Until(() => s.Ask<bool>("select report_to > now() - interval '1 hour' from till.sales"), "the report was read until now");
        s.KillAll(); await s.Backup(); await s.Restore(); Assert.StartsWith("READY", await s.Start("shop"));
        async Task Rows(int from) { for (var i = 0; i < 60; i++) await t.Lie(Row((from + i).ToString(), default)); }
        if (how == "longPageFirst") await Rows(8_000_000);
        var tied = how is "tied" or "tiedDaysAgo" or "longPageFirst"; var first = how == "tiedDaysAgo" ? DateTimeOffset.UtcNow.AddDays(-2) : DateTimeOffset.UtcNow; if (tied) await Rows(9_000_000);
        if (how == "noTime") await t.Lie(Row("4713", default) with { Pack = "nothing" }); if (how == "endOfTime") await t.Lie(Row("4711", DateTimeOffset.MaxValue));
        await t.Bank(ids[5]); if (tied) await t.Mood(new { rows = 50, tie = first, wide = how == "longPageFirst" ? 70 : 0 }); else await t.Mood(new { rows = how == "noTime" ? 1 : 2 });
        var (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var c in Stack.Tills) Assert.StartsWith("READY", await s.Start(c));
        if (tied || how == "noTime")
        {
            await TillShared.Until(async () => (await t.State()).Strange.Any(x => x.Order == "report"), "staff see it"); await Task.Delay(5000, TestContext.Current.CancellationToken); Assert.Null((await t.State()).SalesUntil); Say.Is(Refusals.SalesShut, await t.Buy(kim));
            // the shop shows all of it at last: the next short reading begins there and hears it, nobody has to open
            if (how == "tiedDaysAgo") { await t.Mood(new { }); await TillShared.Ready(t); Assert.Equal("back", (await t.Purse(kim)).Orders.Single(x => x.Order == ids[5]).State); await TillShared.Sound(t); return; }
            Say.Yes(await t.Send<Yes>("/staff/till/sales", new SalesAsk(Guid.NewGuid().ToString(), true, "tester"))); await TillShared.Ready(t); return;
        }
        await TillShared.Ready(t); Assert.Equal("back", (await t.Purse(kim)).Orders.Single(x => x.Order == ids[5]).State); await TillShared.Sound(t);
    }
    /// <summary>A hole found while we sell stays known until somebody has read past it, also when the readings of every minute begin far behind it and the week of the long one is over. What it hid is heard then.</summary>
    [Fact] public async Task HoleStaysWhileWeSell()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var kim = Guid.NewGuid(); var id = await t.Bought(kim); await TillShared.Until(() => s.Ask<bool>("select report_to > now() - interval '1 hour' from till.sales"), "the report was read until now");
        async Task Anew() { s.Kill("till-a"); Assert.StartsWith("READY", await s.Start("till-a")); }        // the first reading of a copy is a long one
        for (var i = 0; i < 60; i++) await t.Lie(Row((9_000_000 + i).ToString(), default)); await t.Mood(new { rows = 50, tie = DateTimeOffset.UtcNow.AddHours(-2) }); await Anew();
        Task<bool> Known() => s.Ask<bool>("select stuck is not null from till.sales"); await TillShared.Until(Known, "the hole is known"); await Task.Delay(6000, TestContext.Current.CancellationToken); Assert.True(await Known()); Say.Yes(await t.Buy(kim));
        await t.Mood(new { }); await s.Sql("update till.sales set report_to = now() + interval '10 days'"); await t.Bank(id); await Anew(); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single(x => x.Order == id).State == "back", "what it hid is heard");
        await TillShared.Until(async () => !await Known(), "and the hole is closed"); await TillShared.Sound(t);
    }
    /// <summary>The backup knows a hole older than the week of the long reading. After the restore it is read first of all, and what it hid is heard before anything is sold.</summary>
    [Fact] public async Task HoleStaysAfterARestore()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var kim = Guid.NewGuid(); var id = await t.Bought(kim); await TillShared.Until(() => s.Ask<bool>("select report_to > now() - interval '1 hour' from till.sales"), "the report was read until now");
        s.KillAll(); await s.Sql("update till.sales set stuck = now() - interval '9 days'"); await s.Backup(); await s.Restore(); Assert.StartsWith("READY", await s.Start("shop")); await t.Bank(id); await t.Mood(new { tie = DateTimeOffset.UtcNow.AddDays(-8) });
        var (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var c in Stack.Tills) Assert.StartsWith("READY", await s.Start(c));
        await TillShared.Ready(t); Assert.Equal("back", (await t.Purse(kim)).Orders.Single().State); Assert.True(await s.Ask<bool>("select stuck is null from till.sales")); await TillShared.Sound(t);
    }
    /// <summary>More of one moment than a page holds: we ask for more at once. A shop that will not show so much hides that moment, not what comes after it.</summary>
    [Theory, InlineData(0), InlineData(500)] public async Task LongMoment(int largest)
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var (one, two) = (await t.Bought(kim), await t.Bought(kim)); var tie = DateTimeOffset.UtcNow;
        await Parallel.ForAsync(0, 600, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) => await t.Lie(Row((9_000_000 + i).ToString(), default)));
        await t.Mood(new { tie, largest }); await t.Bank(one); if (largest > 0) await t.Lie(Row("4711", DateTimeOffset.UtcNow.AddDays(1)));
        async Task<string> Of(string id) => (await t.Purse(kim)).Orders.Single(x => x.Order == id).State;
        if (largest == 0) await TillShared.Until(async () => await Of(one) == "back", "the last of them is heard", 90);
        // a shop that shows no more than this would look just the same, so staff see the moment in both cases
        await TillShared.Until(async () => (await t.State()).Stuck != null, "staff see the moment"); if (largest > 0) Assert.Equal("paid", await Of(one));
        Assert.Equal("paid", await Of(two)); await TillShared.Sound(t);
    }
    /// <summary>Every line twice: fifty lines, and only half as many orders. That is no moment of which something is hidden.</summary>
    [Fact] public async Task TwiceIsNotMore()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var tie = DateTimeOffset.UtcNow; for (var i = 0; i < 30; i++) await t.Lie(Row((9_000_000 + i).ToString(), default)); await t.Mood(new { tie, again = true });
        var kim = Guid.NewGuid(); var one = await t.Bought(kim); await t.Bank(one); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "it is read"); await Task.Delay(4000, TestContext.Current.CancellationToken); Assert.Null((await t.State()).Stuck);
    }
    /// <summary>No answer to a large page is not a no: nothing is passed over, and the next reading hears it.</summary>
    [Fact] public async Task SilenceOnALargePage()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var one = await t.Bought(kim); var tie = DateTimeOffset.UtcNow;
        await Parallel.ForAsync(0, 600, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) => await t.Lie(Row((9_000_000 + i).ToString(), default)));
        await t.Bank(one); await t.Lie(Row("4711", DateTimeOffset.UtcNow.AddDays(1))); await t.Mood(new { tie, largest = 500, largestIs = 503 }); await Task.Delay(8000, TestContext.Current.CancellationToken);
        Assert.Null((await t.State()).Stuck); await t.Mood(new { tie }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "heard after all"); await TillShared.Sound(t);
    }
    /// <summary>TILL-9: the copy knew a hole, and the shop is away. A person cannot open what nobody has read yet.</summary>
    [Fact] public async Task NobodyOpensUnread()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); s.KillAll(); await s.Sql("update till.sales set stuck = now() - interval '1 hour', holed = true"); await s.Backup(); await s.Restore();
        var (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var c in Stack.Tills) Assert.StartsWith("READY", await s.Start(c));
        Say.Yes(await t.Send<Yes>("/staff/till/sales", new SalesAsk(Guid.NewGuid().ToString(), true, "tester"))); await Task.Delay(4000, TestContext.Current.CancellationToken); Assert.Null((await t.State()).SalesUntil);
        Assert.StartsWith("READY", await s.Start("shop")); await TillShared.Ready(t); await TillShared.Sound(t);
    }
    /// <summary>All of one moment, two at a time as asked: nothing is passed over, and what comes again counts once.</summary>
    [Fact] public async Task SameOrderTwiceOnAPage()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var first = DateTimeOffset.UtcNow; var ids = new List<string>(); for (var i = 0; i < 4; i++) ids.Add(await t.Bought(kim));
        await t.Mood(new { tie = first, again = true }); foreach (var id in ids) await t.Bank(id); await TillShared.Until(async () => (await t.Purse(kim)).Orders.All(x => x.State == "back"), "all are heard");
        Assert.Equal(4, await o.Stack.Ask<long>("select count(*) from till.journal where kind = 'back'")); await TillShared.Sound(t);
    }
}
