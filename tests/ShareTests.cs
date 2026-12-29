using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>SHARE: several people pay one thing together.</summary>
public sealed class Share(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static readonly TimeSpan Ripe = TimeSpan.FromHours(73);
    static Guid[] People(int n) => [.. Enumerable.Range(0, n).Select(_ => Guid.NewGuid())];
    static async Task Gifts(Shopping t, long coins, params Guid[] who) { foreach (var w in who) Say.Yes(await t.Gift(w, coins)); }
    static ShareRow Only(PurseAnswer p) => Assert.Single(p.Shares!);
    static string Mine(Said<ShareRow> a) => a.Ok.Share ?? throw new InvalidOperationException("he has paid nothing");
    /// <summary>Everybody has bought coins, long enough ago.</summary>
    static async Task<string[]> Bought(Shopping t, long coins, params Guid[] who) { var all = new List<string>(); foreach (var w in who) all.Add(await t.Ordered(w, coins, coins)); await t.MoveClock(Ripe); await TillShared.Ready(t); return [.. all]; }
    static async Task<string> Whole(Shopping t, string thing, params Guid[] who) { var id = (await t.Open(who[0], who[1..], thing)).Ok.Id; foreach (var w in who[1..]) Say.Yes(await t.Join(w, id)); Assert.Equal("whole", (await t.Purse(who[0])).Shares!.Single(x => x.Id == id).State); return id; }
    static async Task Again(Stack s, Shopping t) { foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); }
    /// <summary>All that the books say, in one text: before a restore and after it.</summary>
    static async Task<string> Story(Stack s)
    {
        var all = new List<string>();
        foreach (var q in new[] { "select id::text, opener::text, sku, coins, place::text, state, why, made::text, until::text, over::text from till.common order by 1", "select common::text, account::text, no, coins from till.common_who order by 1, 3", "select id::text, account::text, sku, coins, common::text, held, made::text, ended::text from till.spending order by 1",
            "select id, free, hold, hold_why, gone from till.lot order by 1", "select account::text, why, lot, coins, array_to_string(ended, ',') as ended, at::text from till.waits order by 1, 2, 3" })
            all.AddRange((await s.Rows(q)).Select(r => string.Join(" ", r.Select(c => $"{c.Key}={c.Value}"))));
        return string.Join("\n", all);
    }
    static async Task PutBack(Stack s, Shopping t)
    {
        await TillShared.Written(s); s.KillAll(); Assert.Equal(0, await TillShared.Unwritten(s)); var before = await Story(s); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); }
        Assert.Equal(before, await Story(s)); await Again(s, t);
    }

    // ---------------------------------------------------------------- SHARE-1, 2: whose coins, and how many
    [Fact] public async Task NobodyElsesCoins()
    {
        var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); await Gifts(T, 150, kim); Say.Yes(await T.Found(kim, $"visit:{s.Stack.Now.UtcDateTime:yyyy-MM-dd}")); await Gifts(T, 40, lee); await Gifts(T, 5000, ann);
        var request = Guid.NewGuid(); var a = (await T.Open(kim, [lee, ann], request: request)).Ok; Assert.Equal(("open", 300L, true, "hat"), (a.State, a.Coins, a.Mine, a.Thing));
        var again = (await T.Open(kim, [lee, ann], request: request)).Ok; Assert.Equal((a.Id, a.Share), (again.Id, again.Share)); Say.Is(Refusals.BadRequest, await T.Open(kim, [lee, ann], "coat", request: request)); Say.Is(Refusals.BadRequest, await T.Open(kim, [lee], request: request)); Say.Is(Refusals.BadRequest, await T.Spend(kim, "hat", request: request));
        // the richest pays for nobody else, and what lies in it buys nothing else and nothing is worn yet
        Say.Yes(await T.Join(ann, a.Id)); Say.Is(Refusals.NotEnough, await T.Join(lee, a.Id)); var k = await T.Purse(kim); Assert.Equal((60, 100), (k.Coins, k.Held)); Assert.Empty(k.Things); Assert.Equal((4900, 100), ((await T.Purse(ann)).Coins, (await T.Purse(ann)).Held)); Say.Is(Refusals.NotEnough, await T.Spend(kim, "hat"));
        await Gifts(T, 60, lee); var r = Guid.NewGuid(); Assert.Equal("whole", (await T.Join(lee, a.Id, request: r)).Ok.State); Assert.Equal("whole", (await T.Join(lee, a.Id, request: r)).Ok.State);
        foreach (var (who, left) in new[] { (kim, 60L), (lee, 0L), (ann, 4900L) }) { var x = await T.Purse(who); Assert.Equal((left, 0, "hat"), (x.Coins, x.Held, Assert.Single(x.Things).Thing)); }
        // found first, then given: the order of TILL-6; and every coin from a lot of him who paid it
        var parts = await s.Stack.Rows($"select l.account = s.account as own, l.found, p.coins from till.part p join till.spending s on s.id = p.spending join till.lot l on l.id = p.lot where s.common = '{a.Id}'"); Assert.All(parts, x => Assert.True((bool)x["own"]!)); Assert.Equal(10L, parts.Where(x => (bool)x["found"]!).Sum(x => (long)x["coins"]!)); Assert.Equal(300L, parts.Sum(x => (long)x["coins"]!)); await TillShared.Sound(T);
    }
    [Fact] public async Task SharesAreEven()
    {
        foreach (var (thing, price, n) in new[] { ("hat", 300, 7), ("hat", 300, 2), ("coat", 900, 8), ("hat", 300, 8), ("car", 40000, 3) })
        {
            var p = People(n); await Gifts(T, 14_000, p[1..]); await Gifts(T, 20_000, p[0]); var a = (await T.Open(p[0], p[1..], thing)).Ok; Assert.Equal(price, a.Who.Sum(w => w.Coins)); Assert.Equal(n, a.Who.Length); Assert.InRange(a.Who.Max(w => w.Coins) - a.Who.Min(w => w.Coins), 0, 1);
            Assert.True(a.Who[0] is { You: true, Paid: true }); foreach (var (who, i) in p[1..].Select((w, i) => (w, i + 1)))
            {
                var his = Only(await T.Purse(who)); Assert.Equal("open", his.State); var share = his.Who.Single(w => w.You).Coins; Assert.Equal(a.Who[i].Coins, share); Say.Is(Refusals.PriceChanged, await T.Join(who, a.Id, share - 1));
                Assert.Equal(i == n - 1 ? "whole" : "open", (await T.Join(who, a.Id, share)).Ok.State); Assert.Equal(share, 14_000 - (await T.Purse(who)).Coins);
            }
        }
        var two = People(2); await Gifts(T, 100, two); Say.Is(Refusals.AmountNotAllowed, await T.Open(two[0], two[1..], "pin")); Say.Is(Refusals.PriceChanged, await T.Open(two[0], two[1..], "hat", 299)); Say.Is(Refusals.NoSuchWare, await T.Open(two[0], two[1..], "nothing")); await TillShared.Sound(T);
    }
    [Fact] public async Task TwoLastAtOnce()
    {
        for (var turn = 0; turn < 12; turn++)
        {
            var p = People(4); await Gifts(T, 1000, p); var id = (await T.Open(p[0], p[1..], "coat")).Ok.Id; var ask = p[1..].Select(w => (w, Guid.NewGuid())).ToArray();
            Assert.All(await Task.WhenAll(ask.Concat(ask).Concat(ask).Select(x => T.Join(x.w, id, request: x.Item2))), Say.Yes);
            foreach (var w in p) { var x = await T.Purse(w); Assert.Equal((775, 0, "coat", "whole"), (x.Coins, x.Held, Assert.Single(x.Things).Thing, Only(x).State)); }
        }
        await TillShared.Sound(T);
    }

    // ---------------------------------------------------------------- SHARE-3: until it is whole, everybody gets his coins back
    [Fact] public async Task OutAgainAndClosed()
    {
        var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); await Gifts(T, 100, p); var id = (await T.Open(kim, [lee, ann])).Ok.Id; var first = Mine(await T.Join(lee, id)); Say.Is(Refusals.NotInvited, await T.Leave(ann, first)); Say.Is(Refusals.NotInvited, await T.Leave(lee, Guid.NewGuid().ToString()));
        var left = (await T.Leave(lee, first)).Ok; Assert.Null(left.Share); Assert.Equal("open", left.State); Assert.Equal((100, 0), ((await T.Purse(lee)).Coins, (await T.Purse(lee)).Held));
        // he pays again, and the older word, sent late once more, takes nothing out
        var second = Mine(await T.Join(lee, id)); Assert.NotEqual(first, second); Say.Yes(await T.Leave(lee, first)); Assert.Equal(100, (await T.Purse(lee)).Held);
        Say.Yes(await T.Leave(kim, Mine(await T.Join(kim, id)))); Assert.Equal((100, 0), ((await T.Purse(kim)).Coins, (await T.Purse(kim)).Held)); Say.Yes(await T.Join(kim, id));       // also the one who opened it
        Say.Is(Refusals.NotYours, await T.Close(lee, id)); Say.Is(Refusals.NotInvited, await T.Close(Guid.NewGuid(), id)); Assert.Equal("void", (await T.Close(kim, id)).Ok.State); Assert.Equal("void", (await T.Close(kim, id)).Ok.State);
        foreach (var w in p) { var x = await T.Purse(w); Assert.Equal((100, 0), (x.Coins, x.Held)); Assert.Empty(x.Shares!); Assert.Empty(x.Things); }
        // who closed it knows; the other one is told
        Assert.DoesNotContain((await T.Purse(kim)).Waits!, w => w.Why == "share"); Assert.DoesNotContain((await T.Purse(ann)).Waits!, w => w.Why == "share"); var told = (await T.Purse(lee)).Waits!.Single(w => w.Why == "share"); Assert.Equal(("share:" + second, 100L), (told.No, told.Coins)); Assert.Empty(told.Ended); Say.Yes(await T.Seen(lee, told.No)); Assert.DoesNotContain((await T.Purse(lee)).Waits!, w => w.Why == "share");
        Say.Is(Refusals.ShareOver, await T.Join(ann, id)); var whole = await Whole(T, "hat", p); foreach (var w in p) Say.Is(Refusals.ShareOver, await T.Leave(w, Only(await T.Purse(w)).Share!)); Say.Is(Refusals.ShareOver, await T.Close(kim, whole)); Assert.All(p, w => Assert.Equal("hat", T.Purse(w).Result.Things.Single().Thing)); await TillShared.Sound(T);
    }
    /// <summary>Yes to a second number for the same share: this number never pays, also after he took his share out and after a restore. A share too many in a damaged journal goes to staff, and the rest opens.</summary>
    [Fact] public async Task YesIsNotPaidTwice()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); await Gifts(t, 1000, p); s.KillAll(); await s.Backup(); await Again(s, t);
        var id = (await t.Open(kim, [lee, ann])).Ok.Id; var other = (await t.Open(kim, [lee, ann])).Ok.Id; var late = Guid.NewGuid(); var share = Mine(await t.Join(lee, id)); Assert.Equal(share, Mine(await t.Join(lee, id, request: late))); Assert.Equal(share, Mine(await t.Join(lee, id, request: late))); Say.Yes(await t.Leave(lee, share));
        async Task Late() { Assert.Null((await t.Join(lee, id, request: late)).Ok.Share); Say.Is(Refusals.BadRequest, await t.Join(lee, other, request: late)); Say.Is(Refusals.BadRequest, await t.Spend(lee, "hat", request: late)); Say.Is(Refusals.BadRequest, await t.Open(lee, [ann], request: late)); Say.Is(Refusals.BadRequest, await t.Buy(lee, request: late)); }
        await Late(); Assert.Equal((1000, 0), ((await t.Purse(lee)).Coins, (await t.Purse(lee)).Held)); await PutBack(s, t); await Late(); Assert.Equal((1000, 0), ((await t.Purse(lee)).Coins, (await t.Purse(lee)).Held));
        Assert.NotEqual(share, Mine(await t.Join(lee, id))); Assert.Equal("whole", (await t.Join(ann, id)).Ok.State); await TillShared.Sound(t);
        // the line in which he left is lost: his first share stands, the second one has no room beside it
        s.KillAll(); var f = s.TillFile.Path; var lines = await File.ReadAllLinesAsync(f, Stop); Assert.Single(lines, l => l.Contains("\"kind\":\"left\"")); await File.WriteAllTextAsync(f, string.Concat(lines.Where(l => !l.Contains("\"kind\":\"left\"")).Select(l => l + "\n")), Stop);
        await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); } await Again(s, t);
        Assert.Contains((await t.State()).Strange, x => x.Said.Contains("second share")); foreach (var w in p) { var x = await t.Purse(w); Assert.Equal(w == kim ? (800, 100) : (900, 0), (x.Coins, x.Held)); Assert.Single(x.Things); } await TillShared.Sound(t);
    }
    /// <summary>OUT-3: it became whole after the backup and the journal is lost. When the money of one goes back, the cities of all are told. Coins that only lay in an open one are no news to a city.</summary>
    [Theory, InlineData(false), InlineData(true)] public async Task WholeOnlyInTheLostJournal(bool closed)
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); var orders = await Bought(t, 1000, p); /* the clock of the till is days ahead of the one that opens the books */ Task<long> News(Guid who) => s.Ask<long>($"select count(*) from till.change where account = '{who}'"); Task Back(Guid who) => TillShared.Until(async () => (await t.Purse(who)).Orders.Single().State == "back", "the bank took it");
        var gone = (await t.Open(kim, [ann, lee])).Ok.Id; Say.Yes(await t.Join(ann, gone)); await t.Bank(orders[2], why: "support"); await Back(ann); Assert.Equal(0, await News(ann)); Say.Yes(await t.Close(kim, gone));
        var id = (await t.Open(kim, [lee])).Ok.Id; s.KillAll(); await s.Backup(); await Again(s, t); Assert.Equal("whole", (await t.Join(lee, id)).Ok.State);
        s.KillAll(); await s.Restore(); File.Delete(s.TillFile.Path); var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(journalIsLost: true, till: true); Assert.True(code == 0, said); await Again(s, t);
        Assert.Equal("open", (await t.Purse(lee)).Shares!.Single(x => x.Id == id).State); if (closed) Say.Yes(await t.Close(kim, id)); await t.Bank(orders[0], why: "support"); await Back(kim); foreach (var w in p) Assert.Equal(1, await News(w));       // ann too, though hers was closed before: nobody can tell any more
        if (closed) { /* the bank asked, not he: the payback is in our books a moment before the journal has it */ await TillShared.Written(s); s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { (code, said) = await s.Open(till: till); Assert.True(code == 0, said); } foreach (var w in p) Assert.Equal(1, await News(w)); await Again(s, t); }
        await TillShared.Sound(t);
    }
    /// <summary>A hundred newer invitations do not hide the one his coins lie in.</summary>
    [Fact] public async Task InvitationsHideNoShare()
    {
        var p = People(22); await Gifts(T, 1000, p); var (ann, lee) = (p[0], p[1]); var id = (await T.Open(lee, [ann, p[2]])).Ok.Id; var share = Mine(await T.Join(ann, id));
        await Task.WhenAll(p[2..].Select(async w => { for (var i = 0; i < 5; i++) Say.Yes(await T.Open(w, [ann])); })); var all = (await T.Purse(ann)).Shares!; Assert.Equal(100, all.Length); Assert.Equal((id, share), (all[0].Id, all[0].Share)); Say.Yes(await T.Leave(ann, share)); await TillShared.Sound(T);
    }
    [Fact] public async Task TimeIsUp()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); await Gifts(t, 1000, p); s.KillAll(); await s.Backup(); await Again(s, t);
        var a = (await t.Open(kim, [lee, ann], "coat")).Ok; Assert.InRange(a.Until - s.Now, TimeSpan.FromDays(6.99), TimeSpan.FromDays(7.01)); Say.Yes(await t.Join(lee, a.Id)); await t.MoveClock(TimeSpan.FromDays(6.9)); await TillShared.Ready(t); var b = (await t.Open(ann, [kim, lee])).Ok.Id; await Task.Delay(1500, Stop); Assert.Equal(1000 - 300, (await t.Purse(kim)).Coins);
        await t.MoveClock(TimeSpan.FromHours(3)); Say.Is(Refusals.ShareOver, await t.Join(ann, a.Id)); await TillShared.Until(async () => (await t.Purse(kim)).Held == 0 && (await t.Purse(lee)).Held == 0, "the coins come back by themselves");
        foreach (var (who, open) in new[] { (kim, 0), (lee, 0), (ann, 100) }) { var x = await t.Purse(who); Assert.Equal((1000 - open, open, b), (x.Coins, x.Held, Only(x).Id)); Assert.Equal(open == 0 ? 1 : 0, x.Waits!.Count(w => w.Why == "share")); }
        await PutBack(s, t); await TillShared.Sound(t);
    }
    /// <summary>SHARE-3, 5: the program dies again and again while coins go in, come out and go back. Afterwards everything adds up, and the journal alone tells the same.</summary>
    [Fact] public async Task KilledWhileGivingBack()
    {
        await using var o = await OwnTill.Make(new() { ["ShopSeconds"] = "1", ["MostBacks"] = "1000" }); var (t, s) = (o.T, o.Stack); var p = People(5); s.KillAll(); await s.Backup(); await Again(s, t); var orders = new List<(Guid Who, string Order)>(); foreach (var w in p) for (var i = 0; i < 4; i++) orders.Add((w, await t.Ordered(w, 1000, 1000))); await t.MoveClock(Ripe); await TillShared.Ready(t);
        async Task<T?> Try<T>(Func<Task<Said<T>>> f) { for (var i = 0; i < 60; i++) try { return (await f()).Value; } catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !Stop.IsCancellationRequested) { await Task.Delay(100, Stop); } return default; }
        using var end = CancellationTokenSource.CreateLinkedTokenSource(Stop); end.CancelAfter(TimeSpan.FromSeconds(25));
        var killer = Task.Run(async () => { for (var i = 0; !end.IsCancellationRequested; i++) { var c = Stack.Tills[i % 2]; await Task.Delay(Random.Shared.Next(200, 1200)); s.Kill(c); Assert.StartsWith("READY", await s.Start(c)); } }, Stop); var opened = 0;
        await Task.WhenAll(p.Select(async (who, i) =>
        {
            for (var n = 0; !end.IsCancellationRequested; n++)
            {
                var r = Guid.NewGuid(); if (Random.Shared.Next(3) == 0 && await Try(() => t.Open(who, [p[(i + 1) % 5], p[(i + 2) % 5]], "hat", request: r)) != null) Interlocked.Increment(ref opened);
                foreach (var x in (await Try(() => t.Send<PurseAnswer>("/v1/purse", null, who)))?.Shares ?? [])
                    if (x.State == "open") { if (x.Share == null) await Try(() => t.Join(who, x.Id, request: Guid.NewGuid())); else if (Random.Shared.Next(4) == 0) await Try(() => t.Leave(who, x.Share)); else if (x.Mine && Random.Shared.Next(6) == 0) await Try(() => t.Close(who, x.Id)); }
                if (n % 12 == 5 && n / 12 < 3) await t.Bank(orders[i * 4 + n / 12].Order, why: "support");
            }
        }));
        await killer; await TillShared.Until(async () => await s.Ask<long>("select count(*) from till.orders where state = 'back'") == (await t.Sales()).Count(x => x.State == "back"), "all paybacks heard"); Assert.True(opened > 10, $"only {opened} opened"); await TillShared.Sound(t);
        var states = (await s.Rows("select state, count(*) as n from till.common group by state")).ToDictionary(x => (string)x["state"]!, x => (long)x["n"]!); TestContext.Current.TestOutputHelper?.WriteLine("SHARE KILLS: " + string.Join(", ", states.Select(x => x.Key + " " + x.Value)));
        await PutBack(s, t); await TillShared.Sound(t);
    }

    // ---------------------------------------------------------------- SHARE-4: nothing for nothing
    [Fact] public async Task OnePayBackEndsIt()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); s.KillAll(); await s.Backup(); await Again(s, t); var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); var orders = await Bought(t, 1000, p); var other = Guid.NewGuid(); await Gifts(t, 1000, other);
        var coat = await Whole(t, "coat", kim, lee, ann); await t.Leave(kim, Guid.NewGuid().ToString()); Say.Yes(await t.Spend(kim, "hat")); var two = (await t.Open(kim, [ann])).Ok.Id; Say.Yes(await t.Join(ann, two)); var three = (await t.Open(lee, [other])).Ok.Id; Say.Yes(await t.Join(other, three));
        var ends = (await t.Purse(lee)).Orders.Single().Ends!; Assert.Equal(2, ends.Length); var before = (await s.Ask<long>("select last from till.out")); await t.Bank(orders[1], why: "support"); await TillShared.Until(async () => (await t.Purse(lee)).Orders.Single().State == "back", "the bank took it");
        var l = await t.Purse(lee); Assert.Equal((0, 0, 0), (l.Coins, l.Held, l.Frozen)); Assert.Empty(l.Things); Assert.Equal(["coat", "hat"], l.Waits!.Single().Ended.Order()); Assert.Equal("back", l.Waits!.Single().Why);
        // the others have their own share back, only that, keep what else they have, and are told
        foreach (var (who, coins, things) in new[] { (kim, 550L, 2), (ann, 850L, 1), (other, 1000L, 0) }) { var x = await t.Purse(who); Assert.Equal((coins, 0, things), (x.Coins, x.Held, x.Things.Length)); Assert.All(x.Things, g => Assert.Equal("hat", g.Thing)); var w = x.Waits!.Single(w => w.Why == "share"); Assert.Equal((who == other ? 150 : 300, who == other ? "hat" : "coat"), (w.Coins, Assert.Single(w.Ended))); }
        Assert.Equal(p.Append(other).Select(x => x.ToString()).Order(), (await s.Rows($"select account::text as a from till.change where n > {before}")).Select(x => (string)x["a"]!).Order());         // OUT-1: the cities hear it of everybody
        Say.Is(Refusals.ShareOver, await t.Join(kim, coat)); await PutBack(s, t); await TillShared.Sound(t);
    }
    [Fact] public async Task PayBackWhileOpen()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); var orders = await Bought(t, 500, p); var id = (await t.Open(kim, [lee, ann], "coat")).Ok.Id; Say.Yes(await t.Join(lee, id));
        // his own wish names the share among what ends with it
        var share = Only(await t.Purse(lee)).Share!; Assert.Equal([share], (await t.Purse(lee)).Orders.Single().Ends!); Say.Is(Refusals.LookAgain, await t.GiveBack(lee, orders[1], [])); Assert.Equal("back", (await t.GiveBack(lee, orders[1], [share])).Ok.State);
        var l = await t.Purse(lee); Assert.Equal((0, 0), (l.Coins, l.Held)); Assert.Empty(l.Waits!); Assert.Equal((200, 300), ((await t.Purse(kim)).Coins, (await t.Purse(kim)).Held)); Assert.Equal("open", Only(await t.Purse(kim)).State);
        Assert.Equal("open", (await t.Join(ann, id)).Ok.State); Say.Is(Refusals.NotEnough, await t.Join(lee, id)); await Gifts(t, 300, lee); Assert.Equal("whole", (await t.Join(lee, id)).Ok.State); await TillShared.Sound(t);
    }
    [Fact] public async Task FrozenWhileOpen()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); s.KillAll(); await s.Backup(); await Again(s, t); var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); var orders = await Bought(t, 500, p); var id = (await t.Open(kim, [lee, ann], "coat")).Ok.Id; var share = Mine(await t.Join(lee, id)); Say.Yes(await t.Join(ann, (await t.Open(lee, [ann])).Ok.Id));
        await t.Bank(orders[1], 100, "support"); await TillShared.Until(async () => (await t.Purse(lee)).Orders.Single().Hold == "staff", "a part went back: a person looks"); var l = await t.Purse(lee); Assert.Equal((0, 0, 350), (l.Coins, l.Held, l.Frozen)); Assert.Equal("hat", Assert.Single(l.Things).Thing);        // the open share is out, what is whole stays until the money is gone
        Assert.Equal(("share:" + share, 300L), l.Waits!.Select(w => (w.No, w.Coins)).Single()); Say.Is(Refusals.NotEnough, await t.Join(lee, id)); Assert.Equal("open", (await t.Join(ann, id, 300)).Ok.State);
        // a word that cannot be true freezes as well
        await t.Lie((await t.Sales()).Single(x => x.Order == orders[0]) with { State = "back", BackCents = 7 }); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().Hold == "staff", "an odd word"); var k = await t.Purse(kim); Assert.Equal((0, 0, 500), (k.Coins, k.Held, k.Frozen)); Assert.Equal("share", Assert.Single(k.Waits!).Why); Assert.Equal([false, false, true], Only(k).Who.Select(w => w.Paid));
        await PutBack(s, t); await TillShared.Sound(t);
    }
    /// <summary>The last one pays while the money of another one goes back: whichever comes first, nobody has the thing and nobody lost a coin.</summary>
    [Fact] public async Task EitherOrder()
    {
        await using var o = await OwnTill.Make(new() { ["MostBacks"] = "1000" }); var (t, s) = (o.T, o.Stack); var all = Enumerable.Range(0, 12).Select(_ => People(3)).ToArray(); var orders = new List<string>(); foreach (var p in all) { orders.Add(await t.Ordered(p[1], 500, 500)); await Gifts(t, 500, p[0], p[2]); } await t.MoveClock(Ripe); await TillShared.Ready(t); var ended = 0;
        for (var i = 0; i < all.Length; i++)
        {
            var (kim, lee, ann) = (all[i][0], all[i][1], all[i][2]); var id = (await t.Open(kim, [lee, ann])).Ok.Id; var share = Mine(await t.Join(lee, id)); var back = i % 2 == 0 ? t.GiveBack(lee, orders[i], [share]) : t.Finish(lee, orders[i]).ContinueWith(async a => { await t.Bank(orders[i], why: "support"); return a.Result; }).Unwrap();
            if (i % 3 > 0) await Task.Delay(i * 4, Stop); var last = await t.Join(ann, id); Say.Yes(last); _ = (await back).Ok; await TillShared.Until(async () => (await t.Purse(lee)).Orders.Single().State == "back", "it went back");
            var state = await s.Ask<string>($"select state from till.common where id = '{id}'"); Assert.Contains(state, new[] { "open", "ended" }); if (state == "ended") ended++; foreach (var w in all[i]) Assert.Empty((await t.Purse(w)).Things);
            foreach (var w in new[] { kim, ann }) { var x = await t.Purse(w); Assert.Equal((500, state == "open" ? 100 : 0), (x.Coins + x.Held, x.Held)); }
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"SHARE EITHER ORDER: {ended} of {all.Length} were whole before the money went back"); await TillShared.Sound(t);
    }

    // ---------------------------------------------------------------- SHARE-5, 6, 7
    [Fact] public async Task HundredAtOnce()
    {
        await using var o = await OwnTill.Make(new() { ["MostBacks"] = "1000" }); var (t, s) = (o.T, o.Stack); var p = People(8); var orders = new List<string>(); foreach (var w in p) for (var i = 0; i < 3; i++) orders.Add(await t.Ordered(w, 2000, 2000)); await t.MoveClock(Ripe); await TillShared.Ready(t);
        for (var turn = 0; turn < 3; turn++)
        {
            var ids = new List<(string Id, Guid[] Who)>(); for (var i = 0; i < 6; i++) { var who = Enumerable.Range(0, 8).OrderBy(_ => Random.Shared.Next()).Take(3 + i % 6).Select(n => p[n]).ToArray(); ids.Add(((await t.Open(who[0], who[1..], "coat")).Ok.Id, who)); }
            var acts = new List<Func<Task>>(); foreach (var (id, who) in ids) { foreach (var w in who[1..]) { acts.Add(async () => { var a = await t.Join(w, id); if (a.No == null && a.Ok.Share is { } mine && Random.Shared.Next(5) == 0) Assert.True((await t.Leave(w, mine)).Refusal is null or Refusals.ShareOver); }); acts.Add(() => t.Join(w, id)); } if (Random.Shared.Next(3) == 0) acts.Add(() => t.Close(who[0], id)); }
            foreach (var order in Enumerable.Range(0, 4).Select(i => orders[turn + i * 6])) acts.Add(() => t.Bank(order, why: "support")); foreach (var w in p) for (var i = 0; i < 4; i++) acts.Add(() => t.Spend(w, "pin"));
            await Task.WhenAll(acts.OrderBy(_ => Random.Shared.Next()).Select(a => a())); await TillShared.Until(async () => await s.Ask<long>("select count(*) from till.orders where state = 'back'") == (await t.Sales()).Count(x => x.State == "back"), "all paybacks heard"); await TillShared.Sound(t);
        }
        Assert.Equal(0, await s.Ask<long>("select deadlocks from pg_stat_database where datname = current_database()"));
    }
    /// <summary>The purse of somebody else who owns the thing is held while the money goes back: the payback stands in the line for it before it holds a later one, his own included.</summary>
    [Fact] public async Task PayBackHoldsAll()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); Guid[] p = [.. People(3).Order()]; var (ann, kim, lee) = (p[0], p[1], p[2]); await Gifts(t, 1000, ann, kim); var order = (await Bought(t, 1000, lee))[0];       // only hers is known to the shop: nothing else waits for that purse
        await Whole(t, "hat", p);
        await using (var c = new Npgsql.NpgsqlConnection(await s.AdminLine()))
        {
            await c.OpenAsync(Stop); await using var x = await c.BeginTransactionAsync(Stop); await using (var q = new Npgsql.NpgsqlCommand($"select 1 from till.purse where account = '{ann}' for update", c, x)) await q.ExecuteNonQueryAsync(Stop);
            await t.Bank(order, why: "support"); await TillShared.Until(async () => await s.Ask<long>("select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock' and query like 'select account from till.purse where account = % for update'") > 0, "the payback waits for her purse");
            await using (var q = new Npgsql.NpgsqlCommand($"select 1 from till.purse where account = '{lee}' for update nowait", c, x)) await q.ExecuteNonQueryAsync(Stop);
            await x.CommitAsync(Stop);
        }
        await TillShared.Until(async () => (await t.Purse(lee)).Orders.Single().State == "back", "it went back"); foreach (var w in new[] { kim, ann }) Assert.Equal((1000, 0), ((await t.Purse(w)).Coins, (await t.Purse(w)).Held)); await TillShared.Sound(t);
    }
    /// <summary>Holds this purse as another act would.</summary>
    static async Task<Npgsql.NpgsqlConnection> Holds(Stack s, Guid who)
    {
        var c = new Npgsql.NpgsqlConnection(await s.AdminLine()); await c.OpenAsync(Stop); await Sql(c, $"begin; select 1 from till.purse where account = '{who}' for update"); return c;
    }
    static async Task Sql(Npgsql.NpgsqlConnection c, string text) { await using var q = new Npgsql.NpgsqlCommand(text, c); await q.ExecuteNonQueryAsync(Stop); }
    static Task Waiting(Stack s, int many) => TillShared.Until(async () => await s.Ask<long>("select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'") >= many, many + " wait");
    /// <summary>It became whole while the payback stood in the line for his purse: it lets go of his, and takes all of them in order.</summary>
    [Fact] public async Task PayBackLooksAgain()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); Guid[] p = [.. People(2).Order()]; var (lee, kim) = (p[0], p[1]); await Gifts(t, 1000, lee); var order = (await Bought(t, 1000, kim))[0]; var id = (await t.Open(kim, [lee])).Ok.Id;
        await using var one = await Holds(s, kim); var joins = t.Join(lee, id); await Waiting(s, 1); await t.Bank(order, why: "support"); await Waiting(s, 2); var other = Holds(s, lee); await Waiting(s, 3); await Sql(one, "commit"); Assert.Equal("whole", (await joins).Ok.State);
        await using var two = await other; await Waiting(s, 1); await Sql(two, $"select 1 from till.purse where account = '{kim}' for update nowait"); Assert.Equal("whole", await s.Ask<string>($"select state from till.common where id = '{id}'")); await Sql(two, "commit");
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "it went back"); Assert.Equal((1000, 0), ((await t.Purse(lee)).Coins, (await t.Purse(lee)).Held)); await TillShared.Sound(t);
    }
    /// <summary>After a lost journal also those who may own it with him are held before the row that counts what the cities hear: else two paybacks would wait for each other.</summary>
    [Fact] public async Task PayBackHoldsAllAfterALoss()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); Guid[] p = [.. People(2).Order()]; var (kim, lee) = (p[0], p[1]); var orders = await Bought(t, 1000, kim, lee); var id = (await t.Open(kim, [lee])).Ok.Id; s.KillAll(); await s.Backup(); await Again(s, t); Assert.Equal("whole", (await t.Join(lee, id)).Ok.State);
        s.KillAll(); await s.Restore(); File.Delete(s.TillFile.Path); var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(journalIsLost: true, till: true); Assert.True(code == 0, said); await Again(s, t);
        await using (var c = await Holds(s, lee)) { await t.Bank(orders[0], why: "support"); var held = 0; await TillShared.Until(async () => (held = await s.Ask<long>($"select count(*) from (select 1 from till.purse where account = '{kim}' for update skip locked) x") == 0 ? held + 1 : 0) == 3, "the payback holds his purse and waits for hers"); await Sql(c, "select 1 from till.out for update nowait"); await Sql(c, "commit"); }
        await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single().State == "back", "it went back"); foreach (var w in new[] { kim, lee }) Assert.Equal(1, await s.Ask<long>($"select count(*) from till.change where account = '{w}'")); await TillShared.Sound(t);
    }
    /// <summary>One whose purses are held by somebody else is closed later, and the others now.</summary>
    [Fact] public async Task OneHoldsUpNoOther()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var p = People(4); await Gifts(t, 1000, p); var first = (await t.Open(p[0], [p[1]])).Ok.Id; var second = (await t.Open(p[2], [p[3]])).Ok.Id; Task<string?> State(string id) => s.Ask<string>($"select state from till.common where id = '{id}'");
        await using var c = await Holds(s, p[0]); await t.MoveClock(TimeSpan.FromDays(7.1)); await TillShared.Until(async () => await State(second) == "void", "the other one is closed", 15); Assert.Equal("open", await State(first)); await Sql(c, "commit"); await TillShared.Until(async () => await State(first) == "void", "and then this one"); await TillShared.Sound(t);
    }
    /// <summary>In and out again costs nothing, so it has an end; and so has a yes for one more number.</summary>
    [Fact] public async Task NotWithoutEnd()
    {
        var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); await Gifts(T, 1000, p); var id = (await T.Open(kim, [lee, ann])).Ok.Id;
        for (var i = 0; i < 50; i++) Say.Yes(await T.Leave(lee, Mine(await T.Join(lee, id)))); Say.Is(Refusals.TooMany, await T.Join(lee, id)); Say.Is(Refusals.TooMany, await T.Open(lee, [ann])); Assert.Equal((1000, 0), ((await T.Purse(lee)).Coins, (await T.Purse(lee)).Held));
        Say.Yes(await T.Join(ann, (await T.Open(kim, [ann, lee])).Ok.Id)); var last = Guid.NewGuid(); var own = (await T.Open(ann, [kim, lee])).Ok.Id; for (var i = 0; i < 20; i++) Say.Yes(await T.Join(ann, own, request: last = Guid.NewGuid())); Say.Is(Refusals.TooMany, await T.Join(ann, own)); Say.Yes(await T.Join(ann, own, request: last)); await TillShared.Sound(T);
    }
    [Fact] public async Task FreshCoinsWait()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var p = People(2); var (kim, lee) = (p[0], p[1]); await Gifts(t, 100, kim); await t.Ordered(kim, 500, 500); await t.Ordered(lee, 100, 100); Say.Is(Refusals.TooFresh, await t.Open(kim, [lee])); Assert.Equal((600, 0), ((await t.Purse(kim)).Coins, (await t.Purse(kim)).Held));
        await Gifts(t, 50, kim); var id = (await t.Open(kim, [lee])).Ok.Id; Assert.Equal((500, 150), ((await t.Purse(kim)).Coins, (await t.Purse(kim)).Held)); Say.Is(Refusals.NotEnough, await t.Join(lee, id)); await t.Ordered(lee, 100, 100); Say.Is(Refusals.TooFresh, await t.Join(lee, id));       // a gift may join at once
        await t.MoveClock(TimeSpan.FromHours(71)); await TillShared.Ready(t); Say.Is(Refusals.TooFresh, await t.Join(lee, id)); await t.MoveClock(TimeSpan.FromHours(2)); await TillShared.Ready(t); Assert.Equal("whole", (await t.Join(lee, id)).Ok.State); await TillShared.Sound(t);
    }
    /// <summary>The lock is about new money: what he has, he may spend, as opener and as one of the others.</summary>
    [Fact] public async Task WhoMayNotBuyStillPays()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var p = People(3); var (kim, lee, ann) = (p[0], p[1], p[2]); await Bought(t, 500, p); var bad = await t.Ordered(kim, 500, 500); await t.Bank(bad, why: "fraud"); await TillShared.Until(async () => (await t.Purse(kim)).Orders.Single(x => x.Order == bad).State == "back", "the fraud is booked"); await t.Buyer(lee, locked: true);
        async Task MayNotBuy() { Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); Say.Is(Refusals.BuyerLocked, await t.Buy(lee)); }
        await MayNotBuy(); var a = await Whole(t, "hat", kim, lee, ann); var b = await Whole(t, "hat", lee, ann, kim); Assert.NotEqual(a, b); foreach (var w in p) { var x = await t.Purse(w); Assert.Equal((300, 0, 2), (x.Coins, x.Held, x.Things.Length)); }
        await MayNotBuy(); await TillShared.Sound(t);
    }
    [Fact] public async Task OnlyTheNamed()
    {
        var p = People(9); await Gifts(T, 1000, p); var kim = p[0]; var id = (await T.Open(kim, p[1..8], "coat")).Ok.Id; Say.Is(Refusals.NotInvited, await T.Join(p[8], id)); Say.Is(Refusals.NotInvited, await T.Join(p[8], Guid.NewGuid().ToString())); Say.Is(Refusals.NotInvited, await T.Join(p[8], "x")); Assert.Empty((await T.Purse(p[8])).Shares!);
        foreach (var others in new Guid[][] { [], p[1..], [kim], [p[1], p[1]], [p[1], kim] }) Say.Is(Refusals.BadRequest, await T.Open(kim, others, "coat"));
        for (var i = 0; i < 4; i++) Say.Yes(await T.Open(kim, [p[1]], "hat")); Say.Is(Refusals.TooMany, await T.Open(kim, [p[1]], "hat")); Say.Yes(await T.Close(kim, id)); Say.Yes(await T.Open(kim, [p[1]], "hat")); await TillShared.Sound(T);
    }
    /// <summary>TILL-24: where the law forbids it nobody pays in, but everybody gets out.</summary>
    [Fact] public async Task ShutTakesNoShare()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var p = People(3); var (kim, ann, lee) = (p[0], p[1], p[2]); await t.Buyer(ann, "US", "USD"); await Gifts(t, 1000, p); var a = (await t.Open(kim, [ann, lee])).Ok; var b = (await t.Open(ann, [kim, lee])).Ok; Say.Yes(await t.Join(kim, b.Id)); var c = (await t.Open(kim, [lee])).Ok;
        Task<Said<Yes>> Shut(string what, string name, bool shut = true) => t.Send<Yes>("/staff/till/shut", new ShutAsk(Guid.NewGuid().ToString(), what, name, shut, "tester", "the law there")); Say.Yes(await Shut("country", "DE"));
        Say.Is(Refusals.ClosedHere, await t.Open(kim, [ann])); Say.Is(Refusals.ClosedHere, await t.Join(lee, a.Id)); Say.Yes(await t.Join(ann, a.Id)); Say.Yes(await t.Leave(kim, Only2(await t.Purse(kim), b.Id))); Assert.Equal("void", (await t.Close(kim, a.Id)).Ok.State);
        Say.Yes(await Shut("country", "DE", false)); Say.Yes(await Shut("way", "share")); Say.Is(Refusals.ClosedHere, await t.Open(ann, [kim])); Say.Is(Refusals.ClosedHere, await t.Join(lee, b.Id)); await t.Bought(kim); await t.MoveClock(TimeSpan.FromDays(7.1)); await TillShared.Until(async () => (await t.Purse(ann)).Held + (await t.Purse(kim)).Held == 0, "time gives back all the same");
        Say.Yes(await Shut("way", "share", false)); await t.Mood(new { down = 1.0, only = "buyer" }); Say.Is(Refusals.ShopAway, await new Shopping(s) { Patience = 0 }.Open(kim, [lee])); await t.Mood(new { }); Say.Yes(await t.Open(kim, [lee])); await TillShared.Sound(t);
        static string Only2(PurseAnswer x, string id) => x.Shares!.Single(r => r.Id == id).Share!;
    }

    /// <summary>SHARE-7: the till speaks of accounts, the door of nobody but the persons of that community.</summary>
    [Fact] public async Task TellsNoAccount()
    {
        var c = new Client(s.Stack); static string Name() => "7656" + Guid.NewGuid().ToString("N")[..12]; var (kim, lee, ann) = (await c.Enter(Name()), await c.Enter(Name()), await c.Enter(Name())); var city = await c.NewCity(kim); var here = new[] { (await c.Pass(kim, city.Id)).Ok.Person, (await c.Pass(lee, city.Id)).Ok.Person, null };
        var a = Guid.Parse(kim.Account); await Gifts(T, 1000, a); Say.Yes(await T.Send<ShareRow>("/v1/purse/share/open", new TillShareAsk(Guid.NewGuid().ToString(), city.Id, "hat", 300, [lee.Account, ann.Account]), a));
        foreach (var who in new[] { kim, lee }) { var row = Only((await c.As<PurseAnswer>(who, "/v1/purse")).Ok); Assert.Equal(here, row.Who.Select(w => w.Who)); Assert.Equal(city.Id, row.Community); }
    }
}
