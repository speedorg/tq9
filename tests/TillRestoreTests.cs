using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;
using Online.Till;

namespace Online.Tests;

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
        var now = await Task.WhenAll(new[] { kim, lee }.Select(t.Purse)); Assert.Equal(JsonSerializer.Serialize(was.Select(x => x with { Looks = 0 })), JsonSerializer.Serialize(now.Select(x => x with { Looks = 0 }))); Assert.All(now.Zip(was), x => Assert.True(x.First.Looks > x.Second.Looks));       // it rises with each opening (OUT-3)
        Assert.True((await t.Spend(kim, "coat", request: r)).Ok.Again);
        await Task.Delay(3000, Stop); Say.Is(Refusals.SalesShut, await t.Buy(kim));                                      // nothing is sold before the shop told what it did meanwhile
        await t.Mood(new { }); await TillShared.Until(async () => (await t.Purse(ann)).Coins == 500, "her coins are found"); await TillShared.Until(async () => (await t.Purse(bob)).Orders.Single().State == "back", "his wish goes on");
        Assert.Equal("back", (await t.GiveBack(kim, kims)).Ok.State); var p = await t.Purse(kim); Assert.Equal(500, p.Coins); Assert.Empty(p.Things); await TillShared.Ready(t); Say.Yes(await t.Buy(kim)); await TillShared.Sound(t);
    }
    /// <summary>TILL-4, 8: a doubt comes back from the journal, and so does what was judged; an order it ended is not charged later.</summary>
    [Theory, InlineData("back", 7), InlineData("unknown", 0)] public async Task DoubtComesBack(string state, long back)
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1" }); var (t, s) = (o.T, o.Stack); var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); var one = await t.Bought(kim); var two = await t.Bought(kim); var open = (await t.Buy(lee)).Ok.Order; await t.Agree(open); var all = (await t.Sales()).ToDictionary(x => x.Order);
        s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        foreach (var id in new[] { one, two }) await t.Lie(all[id] with { State = "part", BackCents = 900 }); await t.Lie(all[open] with { State = state, BackCents = back }); Assert.Equal("failed", (await t.Finish(lee, open)).Ok.State); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 1000, "both frozen");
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
