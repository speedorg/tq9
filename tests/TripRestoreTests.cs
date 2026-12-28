using Online.Contract;
using Online.Kit;
using static Online.Tests.Lives;

namespace Online.Tests;

/// <summary>We ourselves are put back, are away, or our clock jumps (TRIP-10).</summary>
public sealed class TripsAlone
{
    static async Task PutBack(Stack s) { s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); }
    static async Task LogIn(Client c, Land l, int many) { foreach (var p in l.Players.Take(many)) { var was = p.Account; _ = (await c.TryEnter(p)).Ok; Assert.Equal(was, (await c.Me(p)).Ok.Account); } }

    /// <summary>The copy is older than the communities, the people and all their trips. The journal brings back what counts.</summary>
    [Fact] public async Task StormWithRestore()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        var seed = Environment.TickCount; var l = await Land.Make(c, seed, trouble: true); var dice = new Random(seed); var times = 0;
        // an account made after the copy comes back with its number only for somebody who has travelled: so everybody does, once
        l.Trouble = false; foreach (var w in l.Towns) await w.Leave(l.Towns.First(x => x != w), [.. w.D.Own.Keys]); foreach (var w in l.Towns.Concat(l.Towns)) await w.Work(); l.Trouble = true;
        try
        {
            for (var i = 0; i < 400 || l.Abroad <= 3 && i < 1200; i++)
            {
                if (i % 100 == 60) { await PutBack(s); times++; await LogIn(c, l, dice.Next(l.Players.Length)); l.OneAwake(); }        // not everybody comes back at once
                if (dice.Next(120) == 0 && l.Towns[0].D.Know == null) l.Old.Add(l.Towns[0].PutBack(l.Towns[0].D.Copy()));
                await l.Step();
            }
            await LogIn(c, l, 99); await l.Settle();
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException) { throw new InvalidOperationException($"seed {seed}: {e.Message}\n{l.Story}", e); }
        Assert.True(l.Abroad > 3, $"{l.Abroad} seen awake abroad: this storm shows nothing\n{l.Story}"); Console.WriteLine($"TRIPS WITH RESTORE: seed {seed}, {times} times put back, {l.Abroad} times somebody seen awake abroad, {l.Towns.Sum(w => w.D.Own.Values.Sum(p => p.Number))} hand-overs, nobody twice, nobody lost");
    }
    /// <summary>END: after the last permission nobody leaves, whoever is away comes home, and only then the word is told; also after a restore from an older copy.</summary>
    [Fact] public async Task WeEnd()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); var l = await Land.Make(c, 1, 2, 2); s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        await l.Towns[0].Leave(l.Towns[1], [l.Person(0, 0)]); await l.Towns[1].Work(); await l.Towns[1].Work(); await l.Towns[1].Permission(); await l.Pass(TimeSpan.FromSeconds(70)); await l.Towns[1].Permission(); Assert.Single(l.Towns[1].Awake(), a => a.Person == l.Person(0, 1));
        Say.Is(Refusals.BadRequest, await c.Post<EndAnswer>("/staff/end", new EndAsk("another", "tester"))); async Task<KeysAnswer> Keys() => (await c.Get<KeysAnswer>("/v1/keys")).Ok; Assert.Null((await Keys()).Ended);
        // a word that lies there before staff have ended anything ends nothing
        var early = DateTimeOffset.FromUnixTimeSeconds(s.Now.ToUnixTimeSeconds() - 60); s.PutEnded(s.SignEnded(1, early), s.SignEnded(2, early)); await Task.Delay(6500); Assert.Null((await Keys()).Ended); Assert.Equal(0, await s.Ask<long>("select count(*) from travel.centre where last is not null"));
        // a trip that waits for its target hears no
        var open = new LeaveAsk(Guid.NewGuid().ToString(), l.Doors[1].Id, L1, [new(l.Person(1, 1), 1)]) with { To = l.Doors[0].Id }; Assert.Equal("open", (await c.Post<CallAnswer>("/v1/trips/leave", open, l.Doors[1].Auth)).Ok.State);
        // a permission that is being given is waited for, and the time is later than it
        var given = s.Sql("begin; select 1 from travel.centre for key share; select pg_sleep(1.5); update travel.world set given = clock_timestamp(); commit;"); await Task.Delay(400);
        var last = (await c.Post<EndAnswer>("/staff/end", new EndAsk(s.World, "tester"))).Ok.Last; await given; Assert.True(await s.Ask<bool>("select last > (select max(given) from travel.world) from travel.centre")); await Task.Delay(1100);
        Assert.Equal(TripWhy.ServiceEnded, (await c.Post<CallAnswer>("/v1/trips/reserve", new ReserveAsk(l.Doors[1].Id, open.Call, L1, true), l.Doors[0].Auth)).Ok.Why); Assert.Equal(last, (await c.Post<EndAnswer>("/staff/end", new EndAsk(s.World, "tester"))).Ok.Last);
        async Task Shut() { Say.Is(Refusals.ServiceEnded, await c.Post<PermissionAnswer>("/v1/trips/permission", new PermissionAsk(L1, 1, null, 0, []), l.Doors[1].Auth)); var no = (await c.Post<CallAnswer>("/v1/trips/leave", new LeaveAsk(Guid.NewGuid().ToString(), l.Doors[1].Id, L1, [new(l.Person(0, 0), 99)]), l.Doors[0].Auth)).Ok; Assert.Equal(("no", TripWhy.ServiceEnded), (no.State, no.Why)); }
        await Shut(); Assert.False((await l.Doors[1].Alive()).Ok.Ended);
        // one root alone, or another time than that of the last permission: nobody hears it
        s.PutEnded(s.SignEnded(1, last)); await Task.Delay(6500); Assert.Null((await Keys()).Ended); s.PutEnded(s.SignEnded(1, last.AddHours(-1)), s.SignEnded(2, last.AddHours(-1))); await Task.Delay(6500); Assert.Null((await Keys()).Ended);
        s.PutEnded(s.SignEnded(1, last.AddHours(-1)), s.SignEnded(2, last.AddHours(-1)), s.SignEnded(1, last), s.SignEnded(2, last), "a torn li"); string[] word = []; await Later.Until(async () => (await Keys()).Ended is { } w && (word = w).Length == 2, 20); var e = new Ending(s.Book, EndedMemory.None); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(word[0], s.Now)); Assert.Null(e.Take(word[1], s.Now));
        await Later.Until(async () => (await l.Doors[1].Alive()).Ok.Ended && (await l.Doors[1].Alive()).Ok.Ended, 20);
        // whoever is away can still be sent home
        await l.Towns[1].Return(l.Towns[1].D.Guests.Keys.ToArray()); Assert.Empty((await c.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays);
        await PutBack(s); await Shut(); Assert.Equal(last, (await c.Post<EndAnswer>("/staff/end", new EndAsk(s.World, "tester"))).Ok.Last);
        // the journal is lost and forgot the end; both roots have not. Also when staff open the trips in the very first moment
        await s.Sql("update travel.centre set last = null, ended = null, shut = now() - interval '3 hours'"); var file = System.IO.Path.Combine(s.Keys, "ended.jws"); System.IO.File.Move(file, file + ".away"); System.IO.Directory.CreateDirectory(file); await Task.Delay(6500); Say.Is(Refusals.TryAgain, await new Client(s).Post<Yes>("/staff/trips/open"));
        System.IO.Directory.Delete(file); System.IO.File.Move(file + ".away", file); await Later.Until(async () => (await Keys()).Ended is { Length: 2 } && (await Keys()).Ended is { Length: 2 }, 20);
        await s.Sql("update travel.centre set last = null, ended = null, shut = now() - interval '3 hours'"); Say.Yes(await c.Post<Yes>("/staff/trips/open")); await Shut(); await Later.Until(async () => (await Keys()).Ended is { Length: 2 } && (await Keys()).Ended is { Length: 2 }, 20);
    }
    [Fact] public async Task WeWereAway()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); var l = await Land.Make(c, 1, 2, 2); await l.Towns[0].Leave(l.Towns[1], [l.Person(0, 0)]); await l.Towns[1].Work(); await l.Towns[1].Work();
        await l.Towns[1].Permission(); await l.Pass(TimeSpan.FromSeconds(70)); await l.Towns[1].Permission(); Assert.Single(l.Towns[1].Awake(), a => a.Person == l.Person(0, 1));
        // his two hours would be over in a minute; but we were away and do not know whom we named: they begin anew
        await l.Pass(TimeSpan.FromMinutes(119)); s.KillAll(); await s.Sql("update travel.centre set seen = seen - interval '11 minutes'"); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        await l.Pass(TimeSpan.FromSeconds(90)); await Task.Delay(2500); Assert.Single((await c.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays);
        // a jump of our own clock: the same
        await l.Pass(TimeSpan.FromMinutes(117)); await c.MoveClock(TimeSpan.FromMinutes(5)); await Task.Delay(4500); Assert.Single((await c.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays);
        await l.Pass(TimeSpan.FromMinutes(121)); await Later.Until(async () => (await c.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays.Length == 0);
    }
    /// <summary>The copy is older than all of them, and nobody has logged in since. Ban and deletion still reach every community that knows him, and a call with him still ends.</summary>
    [Fact] public async Task OnlyTheJournalKnows()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        var l = await Land.Make(c, 1, 2, 4); await l.Towns[0].Leave(l.Towns[1], [l.Person(0, 0)]); await l.Towns[1].Work(); await PutBack(s);
        // the first life of a city is in the journal too: no other one can take its place unasked
        Say.Is(Refusals.OldLife, await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L2), l.Doors[1].Auth));
        Assert.Equal("open", (await c.Post<CallAnswer>("/v1/trips/leave", new LeaveAsk(Guid.NewGuid().ToString(), l.Doors[1].Id, L1, [new(l.Person(0, 0), 2)]), l.Doors[0].Auth)).Ok is { Why: TripWhy.NotHere } ? "open" : "it forgot where he is");
        var call = Guid.NewGuid().ToString(); Assert.Equal("yes", (await c.Post<CallAnswer>("/v1/trips/return", new ReturnAsk(call, L1, [new(l.Person(0, 1), 2, l.Doors[0].Id)]), l.Doors[1].Auth)).Ok.State);
        call = Guid.NewGuid().ToString(); Assert.Equal("open", (await c.Post<CallAnswer>("/v1/trips/leave", new LeaveAsk(call, l.Doors[1].Id, L1, [new(l.Person(0, 0), 3)]), l.Doors[0].Auth)).Ok.State); await l.Pass(TimeSpan.FromSeconds(61)); await Later.Until(async () => (await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[0].Auth)).Ok.Answers.Any(a => a.Call == call && a.Why == TripWhy.NoAnswer));
        // the number a trip gave him in a community he has never visited, and who was not welcome there, are kept too
        Say.Yes(await c.TryEnter(l.Owner)); var third = await c.NewCity(l.Owner, "Third"); var asks = new LeaveAsk(Guid.NewGuid().ToString(), third.Id, L1, [new(l.Person(0, 0), 4)]); _ = (await c.Post<CallAnswer>("/v1/trips/leave", asks, l.Doors[0].Auth)).Ok; var there = Assert.Single(Assert.Single((await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), third.Auth)).Ok.Reserve).People).Person;
        await PutBack(s); Say.Yes(await c.TryEnter(l.Players[0])); Assert.Equal(there, (await c.Pass(l.Players[0], third.Id)).Ok.Person);
        asks = asks with { Call = Guid.NewGuid().ToString() }; Assert.Equal("open", (await c.Post<CallAnswer>("/v1/trips/leave", asks, l.Doors[0].Auth)).Ok.State); Assert.Equal(TripWhy.NotWelcome, (await c.Post<CallAnswer>("/v1/trips/reserve", new ReserveAsk(l.Doors[0].Id, asks.Call, L1, false, null, [new(there, "banned")]), third.Auth)).Ok.Why);
        await PutBack(s); Say.Yes(await c.TryEnter(l.Players[0])); Assert.Equal(l.Person(0, 0), Assert.Single((await c.Post<CallAnswer>("/v1/trips/leave", asks, l.Doors[0].Auth)).Ok.NotWelcome!)); var turned = Assert.Single((await c.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Turned); Assert.Equal("banned", turned.Why); Assert.True(turned.At < o.Stack.Now - TimeSpan.FromSeconds(1.5), "asked " + turned.At);
        // one who has never travelled is not in the journal: the no does not name him, and he has never left
        await l.Towns[0].Leave(l.Towns[1], [l.Person(2, 0)]); Assert.Equal(new(1, Town.At.Here), l.Towns[0].D.Own[l.Person(2, 0)]);
        Say.Yes(await c.Ban(l.Players[0].Account)); for (var i = 0; i < 2; i++) Assert.Contains((await l.Doors[i].Read("0")).Orders, n => n.Kind == NewsKinds.Banned && n.Who == l.Person(0, i));
        Say.Yes(await c.Post<Yes>("/v1/alive", new AliveAsk(7000, 1, 10, "1"), l.Doors[0].Auth)); Task<bool> Listed() => Shows(c, l.Doors[0].Id); await Later.Until(Listed); Say.Yes(await c.Ban(l.Owner.Account)); await Later.Until(async () => !await Listed());
        Say.Yes(await c.Post<Yes>("/staff/delete", new StaffAsk(l.Owner.Account, "tester"))); Say.Is(Refusals.BadKey, await c.Post<Yes>("/v1/alive", new AliveAsk(7000, 1, 10, "1"), l.Doors[0].Auth));
    }
    /// <summary>A common way home that passed somebody over says the same after a restore, and moves him no further.</summary>
    [Fact] public async Task PassedOverAlsoAfterARestore()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        var l = await Land.Make(c, 1, 2, 4); await l.Towns[0].Leave(l.Towns[1], [l.Person(0, 0), l.Person(2, 0)]); var from = l.Doors[0].Id; var w = (await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[1].Auth)).Ok;
        Assert.Equal("yes", (await c.Post<CallAnswer>("/v1/trips/reserve", new ReserveAsk(from, w.Reserve[0].Call, L1, true), l.Doors[1].Auth)).Ok.State);
        async Task<CallAnswer> Go(string call, params (int Player, long Number)[] who) => (await c.Post<CallAnswer>("/v1/trips/return", new ReturnAsk(call, L1, [.. who.Select(p => new Mover(l.Person(p.Player, 1), p.Number, from))]), l.Doors[1].Auth)).Ok;
        _ = await Go(Guid.NewGuid().ToString(), (0, 2)); var both = Guid.NewGuid().ToString(); (int, long)[] ask = [(0, 7), (2, 2)]; var was = (await Go(both, ask)).People; Assert.Equal(2, was.Length); Assert.All(was, p => Assert.Equal((2L, false), (p.Number, p.Here)));
        await PutBack(s); Assert.Equal(was, (await Go(both, ask)).People);
    }
    static async Task<bool> Shows(Client c, string community) => (await c.Cities()).Any(x => x.Community == community);
    /// <summary>With a lost journal nobody knows who went where: trips stay shut until a person opens them, and every town has to ask anew.</summary>
    [Fact] public async Task JournalLost()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack)); var l = await Land.Make(c, 1, 3, 2); await l.Towns[0].Leave(l.Towns[1], [l.Person(0, 0)]); await l.Towns[1].Work(); s.KillAll(); await s.Backup("before"); File.Delete(s.File.Path);
        var (code, said) = await s.Open(journalIsLost: true); Assert.True(code == 0, said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); c = new Client(s) { Patience = 20 };
        Say.Is(Refusals.TripsShut, await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[0].Auth)); Say.Is(Refusals.TooEarly, await c.Post<Yes>("/staff/trips/open")); 
        // our clock jumps two hours: that is not two hours
        await c.MoveClock(TimeSpan.FromHours(2)); await Task.Delay(4500); Say.Is(Refusals.TooEarly, await c.Post<Yes>("/staff/trips/open")); await s.Sql("update travel.centre set shut = shut - interval '2 hours'"); Say.Yes(await c.Post<Yes>("/staff/trips/open")); Say.Is(Refusals.OldLife, await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[0].Auth));
        Say.Is(Refusals.OldLife, await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[2].Auth));        // also one that had never travelled in the copy
        // which of its lives is the newest we do not know any more, and say so. It names the one it has; one that was put back since comes after it
        Task<Said<KnowAnswer>> Know(int city, string life, string? before) => c.Post<KnowAnswer>("/v1/trips/know", new KnowAsk(life, before), l.Doors[city].Auth); Assert.Null((await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[2].Auth)).No!.Life);
        Assert.Equal(L1, (await Know(2, L1, null)).Ok.Life); _ = (await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[2].Auth)).Ok; Assert.Equal(L1, (await Know(2, L2, null)).No!.Life); Assert.Equal(L2, (await Know(2, L2, L1)).Ok.Life); Say.Is(Refusals.OldLife, await Know(2, L1, L2));
        // the same old copy once more, now with the new journal: it misses the same trips, and says so
        s.KillAll(); await s.Restore("before"); (code, said) = await s.Open(); Assert.True(code == 0, said); Assert.Contains("until staff open", said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        Say.Is(Refusals.TripsShut, await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[0].Auth)); await Task.Delay(4500); await s.Sql("update travel.centre set shut = shut - interval '2 hours'"); Say.Yes(await c.Post<Yes>("/staff/trips/open"));
        Assert.Null((await c.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), l.Doors[0].Auth)).No!.Life); var k = (await Know(0, L2, L1)).Ok; Say.Is(Refusals.OldLife, await Know(0, L1, L2)); Assert.False(Assert.Single(k.Whole([(await c.Post<KnowPart>("/v1/trips/know-part", new KnowPartAsk(L2, k.Revision, 0), l.Doors[0].Auth)).Ok])!.Residents).Here);
    }
}
