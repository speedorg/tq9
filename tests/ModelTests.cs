using System.Text.Json;
using CsCheck;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>Any row of requests of three people against a model of forty lines: the real backend must give the same answer, by name, at every step.</summary>
public abstract class ModelBase(Shared s) : Backend(s)
{
    sealed class Kim(string login) { public string Login = login; public int Account = -1; public Person? P; public int Of = -1, Stamp; public bool Out = true; }
    sealed class Row { public bool Gone; public int Banned; public int Stamp; public string? Real; public List<(string Id, bool Closed)> Cities = []; }

    protected void Run()
    {
        var step = Gen.Select(Gen.Int[0, 11], Gen.Int[0, 2], Gen.Int[0, 5]); var seen = new HashSet<string>(); var all = 0;
        step.Array[4, 40].Sample(steps => { Play(steps, seen, ref all).GetAwaiter().GetResult(); return true; }, iter: 60, threads: 1);
        Assert.True(seen.Count > 20, "not enough different answers: " + string.Join(" ", seen.Order())); TestContext.Current.TestOutputHelper!.WriteLine($"MODEL {all} requests, answers seen: {string.Join(" ", seen.Order())}");
    }
    Task Play((int What, int Who, int N)[] steps, HashSet<string> seen, ref int all) { all += steps.Length; return Play(steps, seen); }
    async Task Play((int What, int Who, int N)[] steps, HashSet<string> seen)
    {
        var run = Guid.NewGuid().ToString("N")[..10]; var kims = Enumerable.Range(0, 3).Select(i => new Kim($"m-{run}-{i}")).ToArray(); var rows = new List<Row>(); var numbers = new Dictionary<(int, string), string>(); var done = "";
        foreach (var (what, who, n) in steps)
        {
            var k = kims[who]; var row = k.Account >= 0 ? rows[k.Account] : null;
            // what his latest session may do
            string? May() => rows[k.Of].Banned > 0 && !rows[k.Of].Gone ? Refusals.Banned : k.Out || rows[k.Of].Gone || rows[k.Of].Stamp != k.Stamp ? Refusals.SessionOver : null;
            async Task Check<T>(string name, string? want, Task<Said<T>> ask) { done += $" {who}:{name}"; var a = await ask; Assert.True(a.Refusal == want, $"after{done}: wanted {want ?? "yes"}, got {a.Refusal ?? "yes"} (trace {a.Trace})"); lock (seen) seen.Add(name + "=" + (want ?? "yes")); }
            if (what <= 1 || k.P == null)
            {
                var p = new Person(k.Login) { Keys = k.P?.Keys ?? [] }; await Check("login", row?.Banned > 0 ? Refusals.Banned : null, C.TryEnter(p)); if (row?.Banned > 0) continue;
                if (row == null) { k.Account = rows.Count; rows.Add(row = new Row()); }
                p.Account = (await C.Me(p)).Ok.Account; row.Real ??= p.Account; Assert.Equal(row.Real, p.Account); Assert.Single(rows, r => r.Real == p.Account); k.P = p; k.Of = k.Account; k.Stamp = row.Stamp; k.Out = false; continue;
            }
            var may = May(); var mine = rows[k.Of]; var open = mine.Cities.Where(c => !c.Closed).ToList(); var anyone = rows.SelectMany(r => r.Cities).ToList();
            switch (what)
            {
                case 2: await Check("me", may, C.Me(k.P)); break;
                case 3: { var a = C.Again(k.P.Refresh); await Check("refresh", k.Out ? Refusals.SessionOver : may, a); Client.Keep(k.P, await a); break; }
                case 4: await Check("logout", may, C.As<Yes>(k.P, "/v1/logout")); if (may == null) k.Out = true; break;
                case 5: await Check("logout-all", may, C.As<Yes>(k.P, "/v1/logout-all")); if (may == null) mine.Stamp++; break;
                case 6: { var a = C.Register(k.P, "City"); await Check("register", may ?? (open.Count >= 3 ? Refusals.TooMany : null), a); if ((await a).Value is { } v) mine.Cities.Add((v.Community, false)); break; }
                case 7 when anyone.Count > 0:
                {
                    var c = anyone[n % anyone.Count]; var own = mine.Cities.Any(x => x.Id == c.Id); await Check("close", may ?? (own ? null : Refusals.NotYours), C.As<Yes>(k.P, "/v1/communities/close", new CommunityAsk(c.Id)));
                    if (may == null && own) mine.Cities[mine.Cities.FindIndex(x => x.Id == c.Id)] = (c.Id, true); break;
                }
                case 8 or 9 when anyone.Count > 0:
                {
                    var c = anyone[n % anyone.Count]; var a = C.Pass(k.P, c.Id); await Check("pass", may ?? (c.Closed ? Refusals.NoSuchCommunity : null), a);
                    if ((await a).Value is { } v) { if (!numbers.TryAdd((k.Of, c.Id), v.Person)) Assert.Equal(numbers[(k.Of, c.Id)], v.Person); Assert.Single(numbers.Values, x => x == v.Person); } break;
                }
                case 10:
                {
                    // staff: ban, free, by the number of his newest account
                    if (row == null) break; var ban = n < 3; await Check(ban ? "ban" : "unban", null, ban ? C.Ban(row.Real!) : C.Unban(row.Real!)); if (ban) { row.Banned++; row.Stamp++; } else row.Banned = 0; break;
                }
                case 11:
                {
                    if (may != null && mine.Gone) { await Check("delete", null, C.Delete(k.P)); break; }
                    await Check("delete", may ?? (open.Count > 0 ? Refusals.OwnsCommunity : null), C.Delete(k.P)); if (may == null && open.Count == 0) { mine.Gone = true; if (k.Account == k.Of) k.Account = -1; } break;
                }
            }
        }
    }
}

public sealed class Model1(Shared s) : ModelBase(s) { [Fact] public void SameAnswersAsASimpleModel() => Run(); }
public sealed class Model2(Shared s) : ModelBase(s) { [Fact] public void SameAnswersAsASimpleModel() => Run(); }

/// <summary>The walks of the Quint models, walked by the real program (models/plain.py makes them).</summary>
public abstract class ReplayBase
{
    static IEnumerable<JsonElement[]> Walks(string name, int part) => File.ReadLines(Path.Combine(AppContext.BaseDirectory, "traces", name + ".jsonl")).Where((_, i) => i % 3 == part).Select(l => JsonSerializer.Deserialize<JsonElement[]>(l)!);
    static int I(JsonElement e, string n) => e.GetProperty(n).GetInt32();
    static string S(JsonElement e, string n) => e.GetProperty(n).GetString()!;

    protected static async Task Door(int part)
    {
        await using var o = await Own.Make(); var c = o.C; int walks = 0, steps = 0, looks = 0, skipped = 0;
        foreach (var walk in Walks("door", part))
        {
            var name = "walk-" + Guid.NewGuid().ToString("N")[..10]; var tickets = new Dictionary<int, string>(); var access = new Dictionary<int, string>(); var refresh = new Dictionary<(int, int), string>(); string? account = null; walks++;
            JsonElement? before = null; var told = "";
            foreach (var step in walk)
            {
                var now = step.GetProperty("state"); var pick = step.GetProperty("pick"); var act = S(step, "do"); told += " " + act; steps++;
                switch (act)
                {
                    case "write":
                    {
                        var w = before!.Value.GetProperty("way").GetProperty(I(pick, "c").ToString()); var t = I(w, "ticket"); var fresh = now.GetProperty("sess").GetArrayLength() > before.Value.GetProperty("sess").GetArrayLength();
                        var used = before.Value.GetProperty("burnt").EnumerateArray().Any(b => b.GetInt32() == t);
                        // the model splits a login in two; whatever came between them made it worthless. From outside a login is one act: Bans.LoginDuringBan does those
                        if (w.GetProperty("stale").GetBoolean() || !fresh && !used) { skipped++; if (fresh) tickets[t] = "worthless"; break; }
                        if (!tickets.TryGetValue(t, out var paper)) tickets[t] = paper = c.Ticket(name, (await c.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge);
                        if (paper == "worthless") break;
                        var a = await c.WithTicket(paper); Assert.True(a.Refusal == (used ? Refusals.TicketUsed : null), $"{told}: {a.Refusal} (trace {a.Trace})");
                        if (a.Value is { } v) { var id = now.GetProperty("sess").EnumerateArray().Max(x => I(x, "id")); access[id] = v.AccessToken; refresh[(id, 0)] = v.RefreshToken; account = (await c.Post<MeAnswer>("/v1/me", null, "Bearer " + v.AccessToken)).Ok.Account; }
                        break;
                    }
                    case "refresh":
                    {
                        var t = pick.GetProperty("t"); if (!refresh.TryGetValue((I(t, "s"), I(t, "gen")), out var token)) break;
                        var a = await c.Again(token); var good = I(now, "seq") > I(before!.Value, "seq"); Assert.True(good == (a.No == null), $"{told}: {a.Refusal ?? "yes"} (trace {a.Trace})");
                        if (a.Value is { } v) { access[I(t, "s")] = v.AccessToken; refresh[(I(t, "s"), I(before.Value, "seq"))] = v.RefreshToken; } break;
                    }
                    case "logout": if (access.TryGetValue(I(pick.GetProperty("s"), "id"), out var way)) Say.Yes(await c.Post<Yes>("/v1/logout", null, "Bearer " + way)); break;
                    case "ban": if (account != null) Say.Yes(await c.Ban(account)); break;
                    case "unban": if (account != null) Say.Yes(await c.Unban(account)); break;
                    case "delete": if (account != null) Say.Yes(await c.Post<Yes>("/staff/delete", new StaffAsk(account, "walk"))); account = null; break;
                    case "tick": await c.MoveClock(TimeSpan.FromSeconds(40)); break;          // one step within the grace of 60 seconds, two are past it
                }
                // after every step: exactly the sessions that live in the model live here
                foreach (var x in now.GetProperty("sess").EnumerateArray())
                {
                    if (!access.TryGetValue(I(x, "id"), out var token)) continue;
                    var lives = !x.GetProperty("ended").GetBoolean() && !now.GetProperty("shut").GetBoolean() && now.GetProperty("accts").EnumerateArray().Any(q => q.GetInt32() == I(x, "acct")) && I(x, "stamp") == I(now, "stamp");
                    var a = await c.Post<MeAnswer>("/v1/me", null, "Bearer " + token, Stack.Copies[looks++ % 2]); Assert.True(lives == (a.No == null), $"{told}: session {I(x, "id")} should {(lives ? "" : "not ")}live, got {a.Refusal ?? "yes"} (trace {a.Trace})");
                }
                before = now;
            }
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"WALKS door: {walks} walks, {steps} steps, {looks} looks at sessions, {skipped} split logins left out");
    }

    protected static async Task Pass(int part)
    {
        await using var o = await Own.Make(); var c = o.C; int walks = 0, steps = 0, joins = 0, yes = 0;
        foreach (var walk in Walks("pass", part))
        {
            var id = Guid.NewGuid().ToString("N")[..10]; var kim = await c.Enter("kim-" + id); var bob = await c.Enter("bob-" + id); var owner = await c.Enter("own-" + id); var clocks = new Dictionary<string, Hand>(); var cities = new Dictionary<string, City>(); walks++; var told = "";
            foreach (var n in new[] { "A", "B" }) { clocks[n] = new Hand(o.Stack.Now.AddMinutes(2)); cities[n] = await c.NewCity(owner); cities[n].Restart(clocks[n]); }
            _ = (await c.Pass(bob, cities["A"].Id)).Ok; var born = o.Stack.Now; var passes = new Dictionary<string, string>(); var last = "0";
            foreach (var step in walk)
            {
                var now = step.GetProperty("state"); var pick = step.GetProperty("pick"); var act = S(step, "do"); told += " " + act; steps++;
                switch (act)
                {
                    case "ask": { var city = S(pick, "c"); passes[Key(city, I(now, "now"))] = (await c.Pass(kim, cities[city].Id)).Ok.Pass; break; }
                    // the model numbers and commits in two steps; from outside it happens at the commit
                    case "commit" when S(pick, "w") == "kim": Say.Yes(await c.Ban(kim.Account)); break;
                    case "commit": Say.Yes(await c.Ban(bob.Account)); Say.Yes(await c.Unban(bob.Account)); break;
                    case "fetch": if (cities[S(pick, "c")].Gate.After is var was) { await cities[S(pick, "c")].Listen(); last = was; } break;
                    case "day": await c.MoveClock(TimeSpan.FromDays(1)); foreach (var h in clocks.Values) h.Go(TimeSpan.FromDays(1)); _ = await Fresh(); break;
                    case "clockBack": clocks["A"].Set(born); break;
                }
                // after every step: every paper at every city, shown by him and by a thief
                foreach (var (key, paper) in passes)
                    foreach (var (n, city) in cities)
                    {
                        var (of, start) = (key[..1], int.Parse(key[1..])); var t = Math.Max(I(now.GetProperty("floor"), n), I(now.GetProperty("clock"), n)); var heard = now.GetProperty("got").EnumerateArray().Any(g => S(g, "city") == n && S(g, "what") == "kim");
                        // a city that never heard from us knows no key yet; the model leaves that out
                        if (city.Gate.Memory().Keys.Text == "") continue;
                        var may = of == n && t < start + 3 && !heard; var no = city.Join(kim, paper); joins++; if (may) yes++; Assert.True(may == (no == null), $"{told}: paper {key} at {n}: model {(may ? "yes" : "no")}, we {no ?? "yes"}"); Assert.NotNull(city.Join(new Person("thief"), paper));
                    }
            }
            async Task<int> Fresh() { if (kim.Access == "") return 0; if ((await c.TryEnter(kim)).No == null) return 1; return 0; }
        }
        Assert.True(yes > 5); TestContext.Current.TestOutputHelper!.WriteLine($"WALKS pass: {walks} walks, {steps} steps, {joins} times at a door, {yes} of them let in");
        static string Key(string city, int day) => city + day;
    }
}
// three at the same time, each with a backend of its own because the walks move the clock
public sealed class Replay1 : ReplayBase { [Fact] public Task DoorWalks() => Door(0); [Fact] public Task PassWalks() => Pass(0); }
public sealed class Replay2 : ReplayBase { [Fact] public Task DoorWalks() => Door(1); [Fact] public Task PassWalks() => Pass(1); }
public sealed class Replay3 : ReplayBase { [Fact] public Task DoorWalks() => Door(2); [Fact] public Task PassWalks() => Pass(2); }
