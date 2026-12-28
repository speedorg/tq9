using Online.Contract;
using Online.Kit;
using static Online.Tests.Lives;

namespace Online.Tests;

/// <summary>Three communities of one owner, their people, and a time that we can let pass.</summary>
public sealed class Land(Client c, Random dice)
{
    public Client C => c;
    Random Dice => dice;
    public Town[] Towns = []; public List<Town> Old = []; public Person Owner = null!; public City[] Doors = [];
    public Person[] Players = [];
    /// <summary>Person number in a town, to the account behind it.</summary>
    public readonly Dictionary<(string Town, string Person), string> Who = [];
    public bool Trouble = true; public int Abroad;
    public static async Task<Land> Make(Client c, int seed, int towns = 3, int players = 6, bool trouble = false)
    {
        var l = new Land(c, new Random(seed)) { Trouble = trouble }; l.Owner = await c.Enter("owner-" + Guid.NewGuid().ToString("N")[..10]); var all = new List<City>(); for (var i = 0; i < towns; i++) all.Add(await c.NewCity(l.Owner, "Town " + i)); l.Doors = [.. all];
        l.Towns = l.Doors.Select(d => new Town(c, d, l.Dice, () => l.Trouble && l.Dice.Next(4) == 0)).ToArray();
        l.Players = await Task.WhenAll(Enumerable.Range(0, players).Select(_ => c.Enter("walker-" + Guid.NewGuid().ToString("N")[..10])));
        foreach (var (p, i) in l.Players.Select((p, i) => (p, i)))
            foreach (var (d, n) in l.Doors.Select((d, n) => (d, n))) { var card = (await c.Pass(p, d.Id)).Ok; l.Who[(d.Id, card.Person)] = p.Account; if (n == i % towns) l.Towns[n].D.Own[card.Person] = new(0, Town.At.Here); }
        return l;
    }
    public string Person(int player, int town) => Who.First(w => w.Key.Town == Doors[town].Id && w.Value == Players[player].Account).Key.Person;

    /// <summary>Time passes for us by moving every moment we have written down into the past; for the towns by their own clocks.</summary>
    public async Task Pass(TimeSpan t)
    {
        var ids = string.Join(",", Doors.Select(d => $"'{d.Id}'")); var by = $"interval '{(long)t.TotalSeconds} seconds'";
        await c.Stack.Sql($"""
            begin; select 1 from travel.world where community in ({ids}) order by community for update;
            update travel.world set given = given - {by}, older = older - {by} where community in ({ids});
            update travel.person set since = since - {by}, keep_until = keep_until - {by} where home in ({ids}) and at <> home;
            update travel.call set asked = asked - {by} where by in ({ids});
            commit;
            """);
        foreach (var w in Towns.Concat(Old)) w.Pass(t);
    }
    /// <summary>What the towns heard when they asked for a permission, and how often.</summary>
    public string Heard => string.Join(", ", Towns.SelectMany(w => w.Log).Where(x => x.Contains("permission: ") || x.Contains("may use")).GroupBy(x => x.Contains("may use") ? "yes" : x[(x.IndexOf("permission: ") + 12)..]).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"));
    public string Story => string.Join("\n", Towns[0].Log.TakeLast(80));
    /// <summary>A copy that was put back may not know his number in a town he has never travelled to: a trip gives him another one there. Whose it is our own tables say.</summary>
    public async Task Learn()
    {
        if (Towns.Concat(Old).All(w => w.Awake().All(a => Who.ContainsKey((w.Id, a.Person))) && w.D.Guests.Keys.All(g => Who.ContainsKey((w.Id, g.Person))))) return;
        foreach (var r in await c.Stack.Rows("select community::text as c, person::text as p, account::text as a from pass.card union select community::text, person::text, account::text from pass.kept")) Who.TryAdd(((string)r["c"]!, (string)r["p"]!), (string)r["a"]!);
    }
    /// <summary>TRIP-1: whoever could be played in two places at once.</summary>
    public void OneAwake()
    {
        var twice = Towns.Concat(Old).SelectMany(w => w.Awake().Select(a => (Home: a.Home, Account: Who[(w.Id, a.Person)], In: w))).GroupBy(a => (a.Home, a.Account)).Where(g => g.Count() > 1).ToArray();
        Abroad += Towns.Sum(w => w.Awake().Count(a => a.Home != w.Id));
        Assert.True(twice.Length == 0, $"awake twice: {string.Join("; ", twice.Select(g => g.Key.Account[..4] + " in " + string.Join(" and ", g.Select(a => a.In.Id[..4] + (a.In.Old ? " (old)" : "")))))}\n{Story}");
    }
    public async Task Step()
    {
        var w = Towns[dice.Next(Towns.Length)]; var all = Old.Count > 0 && dice.Next(3) == 0 ? Old[dice.Next(Old.Count)] : w; if (all.Dead) return;
        switch (dice.Next(20))
        {
            case < 4: { var here = all.D.Own.Where(p => p.Value.State == Town.At.Here).Select(p => p.Key).OrderBy(_ => dice.Next()).Take(dice.Next(1, 5)).ToArray(); await all.Leave(Towns.Where(o => o.Id != all.Id).ElementAt(dice.Next(Towns.Length - 1)), here); break; }
            case < 7: foreach (var t in Towns) await t.Work(); break;
            case < 9: await all.Work(); break;
            case < 12: await all.Permission(); break;
            case 12: await all.Return(all.D.Guests.Keys.OrderBy(_ => dice.Next()).Take(dice.Next(1, 3)).ToArray()); break;
            case 13: await all.Repeat(); break;
            case 14: await all.Late(); break;
            case 15: all.GiveBack(); break;
            case 16: if (dice.Next(3) == 0) w.Restart(); break;
            case 17: { var p = Players[dice.Next(Players.Length)]; if ((await c.Me(p)).No != null) break; foreach (var s in (await c.As<StaysAnswer>(p, "/v1/trips/where")).Ok.Stays.Take(1)) _ = await c.As<StaysAnswer>(p, "/v1/trips/home", new CallHomeAsk(s.Home, s.Number)); break; }
            default: await Pass(TimeSpan.FromSeconds(new[] { 5, 5, 20, 30, 70, 70, 300, 600, 1500, 3500, 7300 }[dice.Next(11)])); foreach (var t in Towns) if (dice.Next(2) == 0) await t.Permission(); break;        // a town asks again and again by itself
        }
        await w.Asks(); if (dice.Next(3) == 0) await all.Word(); await Learn(); OneAwake();
    }
    /// <summary>No more trouble: then everybody is somewhere, once, and we and the towns say the same.</summary>
    public async Task Settle()
    {
        Trouble = false; await Pass(TimeSpan.FromHours(2.2));
        for (var i = 0; i < 6; i++) { foreach (var w in Towns) { await w.Asks(); await w.Repeat(); await w.Work(); await w.Permission(); } await Pass(TimeSpan.FromSeconds(i == 3 ? 7900 : 70)); await Learn(); OneAwake(); }
        foreach (var w in Towns) { await w.Work(); await w.Permission(); await w.Work(); }
        await Learn(); OneAwake(); var guests = Towns.SelectMany(w => w.D.Guests.Keys.Select(g => (g.Home, Account: Who[(w.Id, g.Person)]))).ToHashSet();
        foreach (var w in Towns) foreach (var (p, o) in w.D.Own) Assert.True(o.State == Town.At.Here != guests.Contains((w.Id, Who[(w.Id, p)])) && o.State != Town.At.Leaving, $"lost: {p[..4]} of {w.Id[..4]} is {o.State} {o.Number}\n{Story}");
        Assert.Equal(Players.Length, Towns.Sum(w => w.D.Own.Count));
        foreach (var p in Players) foreach (var s in (await c.As<StaysAnswer>(p, "/v1/trips/where")).Ok.Stays) Assert.True(Towns.Single(w => w.Id == s.At).D.Guests.Any(g => g.Key.Home == s.Home && Who[(s.At, g.Key.Person)] == p.Account && g.Value.Number == s.Number), $"we and the town differ about {p.Account[..4]}\n{Story}");
    }
}

public sealed class Trips(Shared s) : Backend(s)
{
    Task<Said<T>> Say1<T>(Land l, int town, string path, object body) => C.Post<T>("/v1/trips/" + path, body, l.Doors[town].Auth);
    static string New => Guid.NewGuid().ToString();
    /// <summary>Player 0 lives in town 0 and goes to town 1.</summary>
    async Task<(Land L, string Call)> Away(int players = 1)
    {
        var l = await Land.Make(C, 1, 2, players * 2); var call = New; var who = Enumerable.Range(0, players).Select(i => new Mover(l.Person(i * 2, 0), 1)).ToArray();
        Assert.Equal("open", (await Say1<CallAnswer>(l, 0, "leave", new LeaveAsk(call, l.Doors[1].Id, L1, who))).Ok.State); return (l, call);
    }
    async Task<CallAnswer> Yes(Land l, string call) => (await Say1<CallAnswer>(l, 1, "reserve", new ReserveAsk(l.Doors[0].Id, call, L1, true))).Ok;
    /// <summary>The stamp of so many seconds ago, and the town's clock since then.</summary>
    PermissionAsk Asks(Land l, long ran, string? heard = null, long number = 1) => new(L1, ran, heard, 0, [new(l.Person(0, 1), number, l.Doors[0].Id)]);
    async Task<string> Stamp(int seconds) => (await Stack.Ask<string>($"select replace(era::text, '-', '') || '.' || (extract(epoch from clock_timestamp()) * 1000 - {seconds}000)::bigint from travel.centre"))!;
    async Task<PermissionAnswer> May(Land l) => (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 70_000, await Stamp(70)))).Ok;

    /// <summary>TRIP-1, 11: lost, doubled and late letters, towns that start again or are put back while the older one runs on, clocks that run badly.</summary>
    [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(3)] public async Task Storm(int part)
    {
        var seed = Environment.TickCount * 7 + part; var many = int.Parse(Environment.GetEnvironmentVariable("ONLINE_TRIPS") ?? "3"); var (back, steps, moved, abroad) = (0, 0, 0L, 0); var each = new List<string>();
        // in about one storm of ten nobody happens to be abroad with a permission: then more storms, until they show something
        var n = 0; for (; n < many || n < many * 4 && !(moved > n * 5 && abroad > n * 3); n++)
        {
            var dice = new Random(seed + n * 1000); var l = await Land.Make(C, seed + n * 1000, trouble: true); foreach (var w in l.Towns) w.Rate = 0.8 + dice.NextDouble() * 0.45; if (dice.Next(3) == 0) l.Towns[0].Rate = 0.5;
            var copies = l.Towns.Select(w => w.D.Copy()).ToArray();
            try
            {
                for (var i = 0; i < 250; i++, steps++)
                {
                    var one = dice.Next(3); if (dice.Next(30) == 0 && l.Towns[one].D.Know == null) copies[one] = l.Towns[one].D.Copy();
                    if (dice.Next(80) == 0 && l.Towns[one].D.Know == null) { l.Old.Add(l.Towns[one].PutBack(copies[one])); back++; }
                    await l.Step();
                }
                await l.Settle(); moved += l.Towns.Sum(w => w.D.Own.Values.Sum(o => o.Number)); abroad += l.Abroad; each.Add($"{l.Abroad}: {l.Heard}");
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException) { throw new InvalidOperationException($"seed {seed + n * 1000}: {e.Message}\n{l.Story}", e); }
        }
        Assert.True(moved > n * 5 && abroad > n * 3, $"{moved} travelled, {abroad} seen awake abroad: this storm shows nothing. Seed {seed}; {string.Join("; ", each)}"); Console.WriteLine($"TRIPS: seed {seed}, {steps} steps, {moved} hand-overs, {abroad} times somebody seen awake abroad ({string.Join("; ", each)}), {back} towns put back, nobody twice, nobody lost");
    }
    [Fact] public async Task SameAnswer()
    {
        var (l, call) = await Away(); var yes = await Yes(l, call); Assert.Equal("yes", yes.State); var ask = new LeaveAsk(call, l.Doors[1].Id, L1, [new(l.Person(0, 0), 1)]);
        for (var i = 0; i < 3; i++) Assert.Equal("yes", (await Say1<CallAnswer>(l, 0, "leave", ask)).Ok.State);
        Assert.Equal("yes", (await Say1<CallAnswer>(l, 1, "reserve", new ReserveAsk(l.Doors[0].Id, call, L1, false, TripWhy.Full))).Ok.State);
        Say.Is(Refusals.BadRequest, await Say1<CallAnswer>(l, 0, "leave", ask with { To = New }));
        // a "no" is as final, and its number is used up
        call = New; l = await Land.Make(C, 2, 2, 4); ask = new(call, l.Doors[1].Id, L1, [new(l.Person(0, 0), 1)]);
        _ = (await Say1<CallAnswer>(l, 0, "leave", ask)).Ok; Assert.Equal(TripWhy.Full, (await Say1<CallAnswer>(l, 1, "reserve", new ReserveAsk(l.Doors[0].Id, call, L1, false, TripWhy.Full))).Ok.Why); Assert.Equal("no", (await Yes(l, call)).State);
        var a = (await Say1<CallAnswer>(l, 0, "leave", ask)).Ok; Assert.Equal(("no", TripWhy.Full), (a.State, a.Why)); Assert.True(Assert.Single(a.People) is { Here: true, Number: 1 });
        a = (await Say1<CallAnswer>(l, 0, "leave", ask with { Call = New })).Ok; Assert.Equal(TripWhy.OldHandOver, a.Why); Assert.Equal("open", (await Say1<CallAnswer>(l, 0, "leave", ask with { Call = New, People = [new(l.Person(0, 0), 2)] })).Ok.State);
    }
    [Fact] public async Task FourFriends()
    {
        var (l, call) = await Away(4); var w = (await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L1))).Ok; Assert.Equal(4, Assert.Single(w.Reserve).People.Length); Assert.Empty(w.Come);
        await Assert.AllAsync(l.Players, async p => Assert.Empty((await C.As<StaysAnswer>(p, "/v1/trips/where")).Ok.Stays));
        _ = await Yes(l, call); Assert.Equal(4, Assert.Single((await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L1))).Ok.Come).People.Length); Assert.Equal(4, Assert.Single((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Answers).People.Count(p => !p.Here));
        // one of three is away already: the other two stay too
        l = await Land.Make(C, 3, 2, 6); call = New; _ = (await Say1<CallAnswer>(l, 0, "leave", new LeaveAsk(call, l.Doors[1].Id, L1, [new(l.Person(0, 0), 1)]))).Ok; _ = await Yes(l, call);
        var a = (await Say1<CallAnswer>(l, 0, "leave", new LeaveAsk(New, l.Doors[1].Id, L1, [new(l.Person(2, 0), 1), new(l.Person(0, 0), 2), new(l.Person(4, 0), 1)]))).Ok; Assert.Equal(TripWhy.NotHere, a.Why); Assert.Equal(2, a.People.Count(p => p.Here));
    }
    /// <summary>TRIP-5: one of two friends is home already, by himself, when the common way home is asked for. The other must not stay behind for him.</summary>
    [Fact] public async Task FriendsGoHomeEachByHimself()
    {
        var (l, call) = await Away(3); _ = await Yes(l, call); await Stack.Sql($"update travel.person set since = now() - interval '3 hours' where home = '{l.Doors[0].Id}' and account = '{l.Players[0].Account}'");
        var people = Assert.Single((await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L1))).Ok.Come).People; Assert.Equal(2, people.Length);
        var ask = new ReturnAsk(New, L1, [new(l.Person(0, 1), 2, l.Doors[0].Id), .. people.Select(p => p with { Number = p.Number + 1 })]);
        for (var i = 0; i < 2; i++) { var a = (await Say1<CallAnswer>(l, 1, "return", ask)).Ok; Assert.Equal(("yes", null), (a.State, a.Why)); Assert.Equal(3, a.People.Length); Assert.All(a.People, p => Assert.Equal((2L, false), (p.Number, p.Here))); }
        Assert.Equal(3, (await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Back.Length);
        // all home already, and asked under another call: answered for good all the same, and nobody gets another number
        Assert.All((await Say1<CallAnswer>(l, 1, "return", ask with { Call = New })).Ok.People, p => Assert.Equal((2L, false), (p.Number, p.Here)));
        // a wrong number moves nobody
        (l, call) = await Away(2); _ = await Yes(l, call); var b = (await Say1<CallAnswer>(l, 1, "return", new ReturnAsk(New, L1, [new(l.Person(0, 1), 5, l.Doors[0].Id), new(l.Person(2, 1), 2, l.Doors[0].Id)]))).Ok;
        Assert.Equal([(1L, true), (2L, false)], b.People.Select(p => (p.Number, p.Here)).Order());
    }
    /// <summary>Of one of two friends the older life has a permission: the other goes home now, he stays under his number, and a call for him alone is refused until then.</summary>
    [Fact] public async Task OneFriendIsHeld()
    {
        var (l, call) = await Away(2); _ = await Yes(l, call); Assert.Single((await May(l)).Named); _ = (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(L2, L1))).Ok;
        Mover Goes(int player) => new(l.Person(player, 1), 2, l.Doors[0].Id); var a = (await Say1<CallAnswer>(l, 1, "return", new ReturnAsk(New, L2, [Goes(0), Goes(2)]))).Ok;
        Assert.Equal("yes", a.State); Assert.Equal((1L, true), a.People.Where(p => p.Person == l.Person(0, 1)).Select(p => (p.Number, p.Here)).Single()); Assert.Equal((2L, false), a.People.Where(p => p.Person == l.Person(2, 1)).Select(p => (p.Number, p.Here)).Single());
        Say.Is(Refusals.OlderLifeRuns, await Say1<CallAnswer>(l, 1, "return", new ReturnAsk(New, L2, [Goes(0)])));
    }
    /// <summary>Hundreds of old calls whose people have left again do not stand before a new one.</summary>
    [Fact] public async Task OldCallsStandInNobodysWay()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); await Stack.Sql($"insert into travel.call (by, id, kind, target, size, state, asked, home_done) select '{l.Doors[0].Id}', gen_random_uuid(), 'leave', '{l.Doors[1].Id}', 1, 'yes', now() - interval '1 day', true from generate_series(1, 150)");
        Assert.Equal(call, Assert.Single((await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L1))).Ok.Come).Call);
    }
    [Fact] public async Task SilentTarget()
    {
        var (l, call) = await Away(); await l.Pass(TimeSpan.FromSeconds(61)); await Later.Until(async () => (await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Answers.Any(a => a is { State: "no", Why: TripWhy.NoAnswer }));
        Assert.Equal("no", (await Yes(l, call)).State);
    }
    [Fact] public async Task PlacesGivenBack()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); Say.Yes(await Say1<Yes>(l, 1, "done", new DoneAsk(L1, null, [new(l.Doors[0].Id, call, false)])));
        var s = Assert.Single((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Back); Assert.Equal((2L, true), (s.Number, s.Here)); Say.Yes(await Say1<Yes>(l, 0, "done", new DoneAsk(L1, null, null, [new(s.Person, s.Number)]))); Assert.Empty((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Back);
        // said late, when the town has taken him in and may use him, it changes nothing
        (l, call) = await Away(); _ = await Yes(l, call); Assert.Single((await May(l)).Named); Say.Yes(await Say1<Yes>(l, 1, "done", new DoneAsk(L1, null, [new(l.Doors[0].Id, call, false)]))); Assert.Single((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays);
    }
    [Fact] public async Task CallsHome()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); Assert.Single((await May(l)).Named); var stay = Assert.Single((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays); Assert.Equal((l.Doors[1].Id, 1L, false), (stay.At, stay.Number, stay.CalledHome));
        Assert.False(Assert.Single((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/home", new CallHomeAsk(stay.Home, 0))).Ok.Stays).CalledHome);
        Assert.True(Assert.Single((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/home", new CallHomeAsk(stay.Home, 1))).Ok.Stays).CalledHome);
        var p = (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 80_000, await Stamp(80)))).Ok; Assert.Empty(p.Named); Assert.Single(p.LetGo); Assert.Single((await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L1))).Ok.LetGo);
        Assert.Equal("yes", (await Say1<CallAnswer>(l, 1, "return", new ReturnAsk(New, L1, [new(l.Person(0, 1), 2, l.Doors[0].Id)]))).Ok.State); Assert.Empty((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays);
        Assert.Equal(2, Assert.Single((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Back).Number);
    }
    [Fact] public async Task Permission()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); var a = (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 5))).Ok; Assert.Equal((false, TripWhy.ClockDiffers), (a.Given, a.Why)); Assert.Empty(a.Named);
        a = await May(l); Assert.Equal((true, 70_000L, 3600), (a.Given, a.Ran, a.Seconds)); Assert.Equal(1, Assert.Single(a.Named).Number);
        a = (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 72_000, await Stamp(72), 0))).Ok; Assert.True(a.Given); Assert.Empty(a.Named); Assert.Equal((1L, true), (Assert.Single(a.Drop).Number, a.Drop[0].Here));
        // a town cannot ask for people of others
        a = (await Say1<PermissionAnswer>(l, 0, "permission", new PermissionAsk(L1, 0, null, 0, [new(l.Person(1, 0), 0, l.Doors[1].Id)]))).Ok; Assert.False(Assert.Single(a.Drop).Here);
    }
    [Theory, InlineData(0.7, false), InlineData(0.8, true), InlineData(1.25, true), InlineData(1.4, false)] public async Task ClockDiffers(double rate, bool may)
    {
        var (l, call) = await Away(); _ = await Yes(l, call); 
        var a = (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, (long)(600_000 * rate), await Stamp(600)))).Ok; Assert.Equal(may, a.Given); Assert.Equal(may ? 1 : 0, a.Named.Length);
    }
    /// <summary>A clock at 40 of 100 whose first letter came 90 seconds late once looked even. Now it is counted from the moment we gave the stamp. And no stamp from before our time was in doubt counts.</summary>
    [Fact] public async Task LateLettersHideNoSlowClock()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); var first = (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 0))).Ok.Stamp; Assert.False((await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 60_000, first))).Ok.Given);
        Assert.False((await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 60_000, await Stamp(150)))).Ok.Given); var other = (await Stamp(70)).Split('.')[1]; Assert.False((await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 70_000, Guid.NewGuid().ToString("N") + "." + other))).Ok.Given);
        Assert.False((await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 9_000_000, await Stamp(9000)))).Ok.Given); foreach (var odd in new[] { long.MaxValue, long.MinValue }) Assert.False((await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 60_000, (await Stamp(0)).Split('.')[0] + "." + odd))).Ok.Given); Assert.True((await May(l)).Given);
        var twice = Asks(l, 70_000, await Stamp(70)); Say.Is(Refusals.BadRequest, await Say1<PermissionAnswer>(l, 1, "permission", twice with { Guests = [twice.Guests[0], twice.Guests[0] with { Number = 2 }] }));
    }
    /// <summary>He called home, then the town was put back: he waits no longer than the last permission that named him.</summary>
    [Fact] public async Task CalledHomeFromATownPutBack()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); Assert.Single((await May(l)).Named); _ = await C.As<StaysAnswer>(l.Players[0], "/v1/trips/home", new CallHomeAsk(l.Doors[0].Id, 1)); await l.Pass(TimeSpan.FromMinutes(100)); Assert.True((await May(l)).Given);
        _ = (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(New, L1))).Ok; await l.Pass(TimeSpan.FromMinutes(21)); await Later.Until(async () => (await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays.Length == 0);
    }
    /// <summary>Both towns say at the same moment that they have it, each about both calls.</summary>
    [Fact] public async Task DoneCrosses()
    {
        var l = await Land.Make(C, 6, 2, 40); var there = Enumerable.Range(0, 20).Select(_ => New).ToArray(); var here = there.Select(_ => New).ToArray();
        async Task Go(int from, int to, string[] calls) { for (var i = 0; i < 20; i++) { Assert.Equal("open", (await Say1<CallAnswer>(l, from, "leave", new LeaveAsk(calls[i], l.Doors[to].Id, L1, [new(l.Person(i * 2 + from, from), 1)]))).Ok.State); Assert.Equal("yes", (await Say1<CallAnswer>(l, to, "reserve", new ReserveAsk(l.Doors[from].Id, calls[i], L1, true))).Ok.State); } }
        await Go(0, 1, there); await Go(1, 0, here); Came[] Come(int from, string[] calls) => calls.Select((c, i) => new Came(l.Doors[from].Id, c, i % 2 == 0)).ToArray();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async i => Say.Yes(await Say1<Yes>(l, i % 2, "done", i % 2 == 0 ? new DoneAsk(L1, there, Come(1, here)) : new DoneAsk(L1, here, Come(0, there))))));
        for (var i = 0; i < 2; i++) Assert.Equal(10, (await Say1<WorkAnswer>(l, i, "work", new WorkAsk(L1))).Ok.Back.Length);
    }
    /// <summary>More guests than one line of the journal holds are home before anybody hears a permission.</summary>
    [Fact] public async Task FiveHundredAndOne()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); await Stack.Sql($"insert into travel.person (home, account, at, number, call, since) select '{l.Doors[0].Id}', gen_random_uuid(), '{l.Doors[1].Id}', 1, '{call}', now() - interval '3 hours' from generate_series(1, 1100)");
        _ = (await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 0))).Ok; Assert.Equal(1L, await Stack.Ask<long>($"select count(*) from travel.person where at = '{l.Doors[1].Id}' and at <> home"));
    }
    /// <summary>TRIP-8: the other town is dead. Two hours after its last permission he is home, not a minute earlier.</summary>
    [Fact] public async Task DeadCity()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); Assert.Single((await May(l)).Named); await l.Pass(TimeSpan.FromMinutes(119)); await Task.Delay(2500); Assert.Single((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays);
        // by itself: nobody asks, for the question alone would bring him home
        await l.Pass(TimeSpan.FromMinutes(1)); await Later.Until(async () => await Stack.Ask<long>($"select count(*) from travel.person where home = '{l.Doors[0].Id}' and at <> home") == 0); Assert.Empty((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Stays); Assert.Equal(2, Assert.Single((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Back).Number);
    }
    /// <summary>Whoever was never there has a number there before the target is asked, and it is the one his first pass will name.</summary>
    [Fact] public async Task FirstVisitIsATrip()
    {
        var l = await Land.Make(C, 7, 1, 2); var there = await C.NewCity(l.Owner, "There"); var call = New; var people = new[] { new Mover(l.Person(0, 0), 1), new Mover(l.Person(1, 0), 1) };
        Assert.Equal("open", (await Say1<CallAnswer>(l, 0, "leave", new LeaveAsk(call, there.Id, L1, people))).Ok.State); async Task<Arrival> Asked() => Assert.Single((await C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), there.Auth)).Ok.Reserve);
        var first = await Asked(); Assert.Equal(2, first.People.Length); Assert.Equal(first.People.Select(p => p.Person).Order(), (await Asked()).People.Select(p => p.Person).Order());
        var ana = (await C.Pass(l.Players[0], there.Id)).Ok.Person; Assert.Contains(ana, first.People.Select(p => p.Person)); Assert.Equal("yes", (await C.Post<CallAnswer>("/v1/trips/reserve", new ReserveAsk(l.Doors[0].Id, call, L1, true), there.Auth)).Ok.State);
        // a trip and a first pass at the same moment: still one number
        var last = there.Id;
        for (var i = 0; i < 12; i++)
        {
            var next = await C.NewCity(l.Owner, "Next"); Say.Yes(await C.As<Yes>(l.Owner, "/v1/communities/close", new CommunityAsk(last))); last = next.Id; var p = await C.Enter("walker-" + New[..8]); var me = (await C.Pass(p, l.Doors[0].Id)).Ok.Person; var leave = Say1<CallAnswer>(l, 0, "leave", new LeaveAsk(New, next.Id, L1, [new(me, 1)])); var pass = C.Pass(p, next.Id); _ = (await leave).Ok;
            Assert.Equal((await pass).Ok.Person, Assert.Single(Assert.Single((await C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), next.Auth)).Ok.Reserve).People).Person);
        }
    }
    /// <summary>One of two friends may not come: all stay, the others learn who, and only he learns why.</summary>
    [Fact] public async Task NotWelcome()
    {
        var (l, call) = await Away(2); var (ana, ben) = (l.Person(0, 1), l.Person(2, 1)); ReserveAsk No(params Unwelcome[] who) => new(l.Doors[0].Id, call, L1, false, null, who);
        foreach (var bad in new[] { No(new Unwelcome(New, "banned")), No(new Unwelcome(ben, "Because!")), No(new Unwelcome(ben, "")), No(new Unwelcome(ben, "banned")) with { Room = true } }) Say.Is(Refusals.BadRequest, await Say1<CallAnswer>(l, 1, "reserve", bad));
        Assert.Equal(TripWhy.NotWelcome, (await Say1<CallAnswer>(l, 1, "reserve", No(new Unwelcome(ben, "sealed-city")))).Ok.Why);
        for (var i = 0; i < 2; i++)
        {
            var a = i == 0 ? Assert.Single((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Answers) : (await Say1<CallAnswer>(l, 0, "leave", new LeaveAsk(call, l.Doors[1].Id, L1, [new(l.Person(0, 0), 1), new(l.Person(2, 0), 1)]))).Ok;
            Assert.Equal(("no", TripWhy.NotWelcome), (a.State, a.Why)); Assert.Equal(l.Person(2, 0), Assert.Single(a.NotWelcome!)); Assert.True(a.People.All(p => p.Here)); Assert.DoesNotContain("sealed-city", System.Text.Json.JsonSerializer.Serialize(a));
        }
        var why = Assert.Single((await C.As<StaysAnswer>(l.Players[2], "/v1/trips/where")).Ok.Turned); Assert.Equal((l.Doors[0].Id, call, l.Doors[1].Id, "sealed-city"), (why.Home, why.Call, why.By, why.Why)); Assert.Empty((await C.As<StaysAnswer>(l.Players[0], "/v1/trips/where")).Ok.Turned);
    }
    /// <summary>Whoever is banned or about to be deleted goes nowhere: the target is not even asked, and gets no number of him.</summary>
    [Fact] public async Task BannedGoesNowhere()
    {
        var l = await Land.Make(C, 8, 1, 2); var there = await C.NewCity(l.Owner, "There"); LeaveAsk Ask(long number) => new(New, there.Id, L1, [new(l.Person(0, 0), number), new(l.Person(1, 0), number)]); Say.Yes(await C.Ban(l.Players[1].Account));
        var a = (await Say1<CallAnswer>(l, 0, "leave", Ask(1))).Ok; Assert.Equal(TripWhy.NotWelcome, a.Why); Assert.Equal(l.Person(1, 0), Assert.Single(a.NotWelcome!)); Assert.Equal(0, await Stack.Ask<long>($"select count(*) from pass.kept where community = '{there.Id}'"));
        // banned after the target was asked: no yes any more, and the target hears of the ban
        Say.Yes(await C.Unban(l.Players[1].Account)); var ask = Ask(2); Assert.Equal("open", (await Say1<CallAnswer>(l, 0, "leave", ask)).Ok.State); Say.Yes(await C.Ban(l.Players[1].Account));
        Assert.Equal(TripWhy.NotWelcome, (await C.Post<CallAnswer>("/v1/trips/reserve", new ReserveAsk(l.Doors[0].Id, ask.Call, L1, true), there.Auth)).Ok.Why); Assert.Contains((await there.Read("0")).Orders, x => x.Kind == NewsKinds.Banned);
    }
    /// <summary>Two lives of one city say their first word in the same moment: whichever wins, the older one never comes back.</summary>
    [Fact] public async Task TwoFirstWords()
    {
        var owner = await C.Enter("owner-" + New[..8]);
        for (var i = 0; i < 25; i++)
        {
            var city = await C.NewCity(owner); var old = Task.WhenAll(Enumerable.Range(0, 4).Select(_ => C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), city.Auth))); await Task.Delay(i % 5); var know = await C.Post<KnowAnswer>("/v1/trips/know", new KnowAsk(L2, L1), city.Auth); await old;
            Assert.Equal(L2, know.Ok.Life); Say.Is(Refusals.OldLife, await C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), city.Auth)); _ = (await C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L2), city.Auth)).Ok; Say.Yes(await C.As<Yes>(owner, "/v1/communities/close", new CommunityAsk(city.Id)));
        }
        // a first life is no second one: nobody has to wait for an older one
        var fresh = await C.NewCity(owner); Assert.Null((await C.Post<KnowAnswer>("/v1/trips/know", new KnowAsk(L1, null), fresh.Auth)).Ok.NoPermissionBefore); Assert.Equal(1, await Stack.Ask<int>($"select lives from travel.world where community = '{fresh.Id}'"));
    }
    /// <summary>A big community: what we know of it does not fit into one letter.</summary>
    [Fact] public async Task ManyParts()
    {
        var l = await Land.Make(C, 6, 1, 1); var me = l.Doors[0].Id; const int many = 12_000;
        await Stack.Sql($"create temp table m as select gen_random_uuid() as a, gen_random_uuid() as p from generate_series(1, {many}); insert into pass.kept (community, account, person) select '{me}', a, p from m; insert into travel.person (home, account, at, number) select '{me}', a, '{me}', 7 from m");
        var k = (await Say1<KnowAnswer>(l, 0, "know", new KnowAsk(L2, null))).Ok; Assert.InRange(k.Parts, 2, 20); var parts = new List<KnowPart>(); for (var n = 0; n < k.Parts; n++) { parts.Add((await Say1<KnowPart>(l, 0, "know-part", new KnowPartAsk(L2, k.Revision, n))).Ok); Assert.InRange(parts[n].Text.Length, 1, 1_000_000); }
        Assert.Equal(many, k.Whole(parts)!.Residents.Count(p => p.Number == 7)); Assert.Null(k.Whole([parts[1], parts[0], .. parts[2..]])); Assert.Null(k.Whole(parts[..^1])); Assert.Equal(parts[1], (await Say1<KnowPart>(l, 0, "know-part", new KnowPartAsk(L2, k.Revision, 1))).Ok);
        // asked anew, the parts are of a new moment, and the older ones are gone: nobody mixes two
        var again = (await Say1<KnowAnswer>(l, 0, "know", new KnowAsk(L2, null))).Ok; Assert.NotEqual(k.Revision, again.Revision); Say.Is(Refusals.NoSuchRevision, await Say1<KnowPart>(l, 0, "know-part", new KnowPartAsk(L2, k.Revision, 0)));
    }
    [Fact] public async Task CityPutBack()
    {
        var (l, call) = await Away(); _ = await Yes(l, call); Assert.Single((await May(l)).Named); 
        // it names its new life itself, and we never give it another one; what we know comes in parts of one moment
        var k = (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(L2, L1))).Ok; Assert.Equal(L2, k.Life); Assert.NotNull(k.NoPermissionBefore); var part = (await Say1<KnowPart>(l, 1, "know-part", new KnowPartAsk(L2, k.Revision, 0))).Ok; Assert.Equal(1, k.Parts);
        var g = Assert.Single(k.Whole([part])!.Guests); Assert.Equal((l.Doors[0].Id, call, l.Person(0, 1), 1L), (g.From, g.Call, g.Person, g.Number)); Assert.Null(k.Whole([])); Assert.Null(k.Whole([part with { Revision = New }])); Assert.Null((k with { Sum = new string('0', 64) }).Whole([part]));
        Say.Is(Refusals.NoSuchRevision, await Say1<KnowPart>(l, 1, "know-part", new KnowPartAsk(L2, New, 0))); Say.Is(Refusals.NoSuchRevision, await Say1<KnowPart>(l, 1, "know-part", new KnowPartAsk(L2, k.Revision, 1))); Say.Is(Refusals.OldLife, await Say1<KnowPart>(l, 1, "know-part", new KnowPartAsk(L1, k.Revision, 0)));
        Assert.Equal(L2, (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(L2, L1))).Ok.Life); Say.Is(Refusals.OldLife, await Say1<PermissionAnswer>(l, 1, "permission", Asks(l, 80_000))); Say.Is(Refusals.OldLife, await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L1)));
        Say.Is(Refusals.OlderLifeRuns, await Say1<CallAnswer>(l, 1, "return", new ReturnAsk(New, L2, [new(l.Person(0, 1), 2, l.Doors[0].Id)])));
        async Task<PermissionAsk> Two() => Asks(l, 100_000, await Stamp(100)) with { Life = L2 }; await l.Pass(TimeSpan.FromMinutes(118)); Assert.Equal(TripWhy.OlderLifeRuns, (await Say1<PermissionAnswer>(l, 1, "permission", await Two())).Ok.Why);
        // when the older one must be silent, its guests are still there for the new one
        await l.Pass(TimeSpan.FromMinutes(3)); await Task.Delay(2500); Assert.Single((await Say1<PermissionAnswer>(l, 1, "permission", await Two())).Ok.Named);
        Assert.Equal(L3, (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(L3, L2))).Ok.Life); Say.Is(Refusals.OldLife, await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(L2, L1)));
        // a question that comes late, overtaken by newer ones, makes no life
        Assert.Equal(L3, (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(New, L1))).No!.Life);
        // a life that is over never comes back, whatever it says it knows
        foreach (var over in new[] { L1, L2 }) Assert.Equal(L3, (await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(over, L3))).No!.Life); Say.Is(Refusals.BadRequest, await Say1<KnowAnswer>(l, 1, "know", new KnowAsk(L3, L3))); _ = (await Say1<WorkAnswer>(l, 1, "work", new WorkAsk(L3))).Ok;
    }
    [Fact] public async Task WhoMayNot()
    {
        var l = await Land.Make(C, 4, 2, 2); var other = await Land.Make(C, 5, 1, 1); LeaveAsk To(string to, long number = 1) => new(New, to, L1, [new(l.Person(0, 0), number)]);
        Assert.Equal(TripWhy.OtherOwner, (await Say1<CallAnswer>(l, 0, "leave", To(other.Doors[0].Id))).Ok.Why); Assert.Equal(TripWhy.NoSuchCommunity, (await Say1<CallAnswer>(l, 0, "leave", To(New, 2))).Ok.Why);
        var third = await C.NewCity(l.Owner, "Third"); Assert.Equal(TripWhy.OldHandOver, (await Say1<CallAnswer>(l, 0, "leave", To(third.Id, 9))).Ok.Why); Say.Is(Refusals.BadRequest, await Say1<CallAnswer>(l, 0, "leave", To(l.Doors[0].Id, 4)));
        Say.Is(Refusals.NoSuchCall, await Say1<CallAnswer>(l, 1, "reserve", new ReserveAsk(l.Doors[0].Id, New, L1, true)));
        // of somebody nobody knows: a no as final as any other, also when he is known later
        var odd = new LeaveAsk(New, l.Doors[1].Id, L1, [new(New, 1)]); for (var i = 0; i < 2; i++) { var a = (await Say1<CallAnswer>(l, 0, "leave", odd)).Ok; Assert.Equal(TripWhy.GoneSince, a.Why); Assert.Empty(a.People); } Assert.Contains((await Say1<WorkAnswer>(l, 0, "work", new WorkAsk(L1))).Ok.Answers, a => a.Call == odd.Call);
        // two calls about one person: the second hears busy; whoever is deleted goes nowhere, and nothing of him stays
        var first = To(l.Doors[1].Id, 3); Assert.Equal("open", (await Say1<CallAnswer>(l, 0, "leave", first)).Ok.State); Assert.Equal(TripWhy.Busy, (await Say1<CallAnswer>(l, 0, "leave", To(l.Doors[1].Id, 3))).Ok.Why);
        Say.Yes(await C.Delete(l.Players[0])); Assert.NotEqual("yes", (await Yes(l, first.Call)).State); Assert.Equal(0L, await Stack.Ask<long>($"select count(*) from travel.person where account = '{l.Players[0].Account}'"));
    }
}
