using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>A community as it should behave towards us in trips: what it has on its disk, what it only remembers, and a clock that may run badly.</summary>
public sealed class Town(Client c, City door, Random dice, Func<bool> trouble)
{
    public enum At { Here, Leaving, Away }
    public sealed record One(long Number, At State);
    public sealed record Out(string Call, string Kind, string Other, Mover[] People);
    /// <summary>Everything a backup of the community has. Written before anything is said to anybody.</summary>
    public sealed class Disk
    {
        public string Life = Lives.L1; public string? Know;
        public Dictionary<string, One> Own = []; public Dictionary<(string Home, string Person), (long Number, string Call)> Guests = []; public HashSet<(string, string)> Rooms = []; public Dictionary<string, Out> Outs = []; public HashSet<string> Told = [], Ended = [];
        /// <summary>The hourly word: the number of the last one that got a yes, and the one that waits for it.</summary>
        public long N, Change; public string Sum = ""; public WordAsk? Waits;
        public Disk Copy() => new() { N = N, Sum = Sum, Change = Change, Waits = Waits, Life = Life, Know = Know, Own = new(Own), Guests = new(Guests), Rooms = [.. Rooms], Told = [.. Told], Ended = [.. Ended], Outs = new(Outs) };
    }
    public string Id => door.Id;
    public Disk D = new();
    public double Rate = 1; public bool Old, Dead;
    int run; string? saw = Lives.L1; KnowAnswer? head; readonly Dictionary<int, KnowPart> got = []; double ran = dice.Next(1_000_000); List<(string Stamp, double Ran)> heard = []; List<(long At, long Sum)> passed = [(0, 0)];
    (double Until, HashSet<(string, string, long)> Named) may = (0, []);
    readonly List<Func<Task>> late = [];
    public List<string> Log = [];
    void Note(string s) => Log.Add($"{Id[..4]}{(Old ? " (old)" : "")} life {D.Life[..8]}: {s}");

    public void Pass(TimeSpan t) { ran += t.TotalMilliseconds * Rate; passed.Add((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), passed[^1].Sum + (long)t.TotalMilliseconds)); }
    /// <summary>Time passes here in jumps, which a stamp of ours cannot know: it is moved back by what was jumped since it was given.</summary>
    string? Moved(string? stamp)
    {
        if (stamp?.Split('.') is not { } p) return null; var at = long.Parse(p[1]); return $"{p[0]}.{at - (passed[^1].Sum - passed.Last(x => x.At <= at).Sum)}";
    }
    /// <summary>Whom somebody could play here now. In an older life that runs on we cannot forbid its own people, only its guests (TRIP-9).</summary>
    public IEnumerable<(string Home, string Person)> Awake() => D.Know != null || Dead ? [] :
        (Old ? [] : D.Own.Where(p => p.Value.State == At.Here).Select(p => (Id, p.Key))).Concat(D.Guests.Where(g => ran < may.Until && may.Named.Contains((g.Key.Home, g.Key.Person, g.Value.Number)) && !Leaves(g.Key.Person)).Select(g => g.Key));
    bool Leaves(string person) => D.Outs.Values.Any(o => o.Kind == "return" && o.People.Any(p => p.Person == person));

    /// <summary>A letter: it may never arrive, arrive twice or much later; and so may its answer.</summary>
    async Task Send<T>(string path, object body, Action<T> then, Action<No>? no = null)
    {
        async Task Go(bool listen) { var a = await c.Post<T>((path[0] == '/' ? path : "/v1/trips/" + path), body, door.Auth); if (!listen || Dead) return; if (a.No is { } n) { Note($"{path}: {n.Refusal}"); if (n.Refusal == Refusals.OldLife && Old) Dead = true; no?.Invoke(n); } else then(a.Ok); }
        if (!trouble()) { await Go(true); return; }
        switch (dice.Next(5))
        {
            case 0: break;
            case 1: await Go(false); break;
            case 2: late.Add(() => Go(false)); break;
            case 3: { var a = await c.Post<T>((path[0] == '/' ? path : "/v1/trips/" + path), body, door.Auth); if (a.No == null) late.Add(() => { if (!Dead) then(a.Ok); return Task.CompletedTask; }); break; }
            default: await Go(true); await Go(true); break;
        }
    }
    /// <summary>WORD: only an older life may ever hear that it was put back.</summary>
    public async Task Word()
    {
        if (D.Know != null) return; var mine = D; var w = D.Waits ??= new(D.Life, D.N + 1, ++D.Change, D.Sum = Guid.NewGuid().ToString("N"));
        await Send<Yes>("/v1/word", w, _ => { if (D == mine && D.Waits == w) { D.N = w.Number; D.Waits = null; } }, no => { if (no.Refusal == Refusals.SetBack && !Old) Assert.Fail($"{Id[..4]} is healthy and hears set-back for its word {w.Number}, change {w.Change}"); });
    }
    public async Task Late() { if (late.Count == 0) return; var i = dice.Next(late.Count); var one = late[i]; late.RemoveAt(i); await one(); }

    public async Task Leave(Town to, string[] who, Func<string, string>? number = null)
    {
        if (D.Know != null || who.Length == 0 || who.Any(p => D.Own[p].State != At.Here)) return;
        foreach (var p in who) D.Own[p] = new(D.Own[p].Number + 1, At.Leaving);
        var o = new Out(Guid.NewGuid().ToString(), "leave", to.Id, who.Select(p => new Mover(p, D.Own[p].Number)).ToArray()); D.Outs[o.Call] = o; Note($"leave {o.Call[..4]} to {to.Id[..4]}: {string.Join(",", o.People.Select(p => p.Person[..4] + " " + p.Number))}"); await Ask(o);
    }
    public async Task Return((string Home, string Person)[] who)
    {
        who = who.Where(g => D.Guests.ContainsKey(g) && !Leaves(g.Person)).ToArray(); if (D.Know != null) return;
        foreach (var g in who.GroupBy(g => g.Home))
        { var o = new Out(Guid.NewGuid().ToString(), "return", g.Key, g.Select(p => new Mover(p.Person, D.Guests[p].Number + 1, p.Home)).ToArray()); D.Outs[o.Call] = o; Note($"return {o.Call[..4]}: {string.Join(",", o.People.Select(p => p.Person[..4] + " " + p.Number))}"); await Ask(o); }
    }
    Task Ask(Out o) => o.Kind == "leave" ? Send<CallAnswer>("leave", new LeaveAsk(o.Call, o.Other, D.Life, o.People), Hear) : Send<CallAnswer>("return", new ReturnAsk(o.Call, D.Life, o.People), Hear);
    public async Task Repeat() { if (D.Know == null) foreach (var o in D.Outs.Values.ToArray()) await Ask(o); }

    void Hear(CallAnswer a)
    {
        if (a.State == "open" || !D.Outs.Remove(a.Call, out var o)) return; if (o.Kind == "leave") D.Told.Add(a.Call);
        Note($"{o.Kind} {a.Call[..4]} is {a.State} {a.Why}");
        foreach (var s in a.People) if (o.Kind == "leave") Own(s); else Guest(s);
        // whom a no does not name the centre does not know: he has never left
        if (o.Kind == "leave" && a.State == "no") foreach (var p in o.People) if (D.Own.TryGetValue(p.Person, out var had) && had == new One(p.Number, At.Leaving)) D.Own[p.Person] = new(p.Number, At.Here);
    }
    /// <summary>What has a higher number than ours is newer than what we know; the same number is the answer to what we asked.</summary>
    void Own(Stands s)
    {
        if (s.Home != Id || D.Own.TryGetValue(s.Person, out var had) && s.Number < had.Number) return;
        D.Own[s.Person] = new(s.Number, s.Here ? At.Here : At.Away); Note($"{s.Person[..4]} {(s.Here ? "is here" : "is away")} {s.Number}");
    }
    void Guest(Stands s)
    {
        if (!D.Guests.TryGetValue((s.Home, s.Person), out var had) || s.Number < had.Number) return;
        if (s.Here) D.Guests[(s.Home, s.Person)] = (s.Number, had.Call); else D.Guests.Remove((s.Home, s.Person)); Note($"guest {s.Person[..4]} {(s.Here ? "stays" : "is gone")} {s.Number}");
    }
    public async Task Work()
    {
        if (D.Know != null) return; WorkAnswer? w = null; D.Told.ExceptWith(D.Ended); D.Ended.Clear(); string[] knew = [.. D.Outs.Keys, .. D.Told]; await Send<WorkAnswer>("work", new WorkAsk(D.Life), a => w = a); if (w == null) return;
        if (!Old && w.Calls.Except(knew).Except(D.Outs.Keys).Except(D.Told).FirstOrDefault() is { } strange) Assert.Fail($"{Id[..4]} is healthy and hears of a call {strange[..4]} that it does not know");
        foreach (var a in w.Answers) Hear(a);
        foreach (var s in w.Back) Own(s);
        var come = new List<Came>();
        foreach (var a in w.Come)
        {
            var took = D.Rooms.Remove((a.From, a.Call));
            if (took) foreach (var p in a.People) if (!D.Guests.TryGetValue((a.From, p.Person), out var had) || had.Number < p.Number) D.Guests[(a.From, p.Person)] = (p.Number, a.Call);
            took |= a.People.Any(p => D.Guests.TryGetValue((a.From, p.Person), out var g) && g.Call == a.Call); come.Add(new(a.From, a.Call, took)); Note($"come {a.Call[..4]} {took}");
        }
        foreach (var a in w.Reserve)
        {
            var room = dice.Next(8) != 0; if (room) D.Rooms.Add((a.From, a.Call)); Note($"reserve {a.Call[..4]} {room}");
            await Send<CallAnswer>("reserve", (room || dice.Next(2) == 0 ? new ReserveAsk(a.From, a.Call, D.Life, room, room ? null : TripWhy.Full) : new(a.From, a.Call, D.Life, false, null, [new(a.People[0].Person, "banned")])), r => { if (r.State == "no") D.Rooms.Remove((a.From, a.Call)); }, no => { if (no.Refusal == Refusals.NoSuchCall) D.Rooms.Remove((a.From, a.Call)); });
        }
        var done = new DoneAsk(D.Life, w.Answers.Select(a => a.Call).ToArray(), [.. come], w.Back.Select(s => new Mover(s.Person, s.Number)).ToArray());
        if (done.Answers!.Length + done.Come!.Length + done.Back!.Length > 0) await Send<Yes>("done", done, _ => D.Ended.UnionWith(done.Answers));
        await Return(w.LetGo.Select(p => (p.Home!, p.Person)).ToArray());
    }
    public async Task Permission()
    {
        if (D.Know != null) return; var mine = run; var old = heard.LastOrDefault(h => ran - h.Ran >= 60_000 * Math.Max(1, Rate));
        await Send<PermissionAnswer>("permission", new PermissionAsk(D.Life, (long)ran, Moved(old.Stamp), (long)old.Ran, D.Guests.Where(g => !Leaves(g.Key.Person)).Select(g => new Mover(g.Key.Person, g.Value.Number, g.Key.Home)).ToArray()), a =>
        {
            foreach (var s in a.Drop) Guest(s);
            if (run == mine) { heard.Add((a.Stamp, ran)); if (heard.Count > 20) heard.RemoveAt(0); }
            if (!a.Given || run != mine || a.Ran + a.Seconds * 1000.0 <= may.Until) { Note("permission: " + (a.Why ?? "late")); return; }
            may = (a.Ran + a.Seconds * 1000.0, a.Named.Select(n => (n.Home!, n.Person, n.Number)).ToHashSet()); Note($"may use {a.Named.Length} for an hour");
        });
    }
    /// <summary>The places it had written down are given back: it waited too long.</summary>
    public void GiveBack() { if (D.Rooms.Count > 0) { Note("gives places back"); D.Rooms.Clear(); } }
    public void Restart() { Note("starts again"); run++; heard = []; ran = dice.Next(1_000_000); may = (0, []); late.Clear(); }

    /// <summary>A copy is put back. The one that ran until now may run on somewhere as the older life.</summary>
    public Town PutBack(Disk copy)
    {
        var old = new Town(c, door, dice, trouble) { D = D, Rate = Rate, Old = true, run = run, heard = [.. heard], passed = [.. passed], ran = ran, may = may, Log = Log }; old.late.AddRange(late);
        D = copy.Copy(); Restart(); D.Know = Guid.NewGuid().ToString(); saw = D.Life; Note("is put back"); return old;
    }
    public async Task Asks()
    {
        if (D.Know is not { } request) return;
        if (head?.Life != request) await Send<KnowAnswer>("know", new KnowAsk(request, saw), k => { if (D.Know == request && k.Life == request) { head = k; got.Clear(); } },
            no => { if (no is { Refusal: Refusals.OldLife } && D.Know == request) { saw = no.Life; D.Know = Guid.NewGuid().ToString(); } });
        if (head is not { } h || h.Life != D.Know) return;
        for (var n = 0; n < h.Parts; n++) if (!got.ContainsKey(n)) await Send<KnowPart>("know-part", new KnowPartAsk(h.Life, h.Revision, n), p => { if (p.Revision == head?.Revision) got[p.Part] = p; }, no => { if (no.Refusal == Refusals.NoSuchRevision) head = null; });
        if (head != h || D.Know != h.Life || got.Count < h.Parts || h.Whole([.. got.OrderBy(g => g.Key).Select(g => g.Value)]) is not { } all) return;
        D = new() { Life = h.Life, N = h.Last?.Number ?? 0, Own = D.Own.Keys.ToDictionary(p => p, _ => new One(0, At.Here)) };        // whom the centre does not name has never travelled
        foreach (var s in all.Residents) D.Own[s.Person] = new(s.Number, s.Here ? At.Here : At.Away);
        foreach (var g in all.Guests) D.Guests[(g.From, g.Person)] = (g.Number, g.Call); Note($"knows: {all.Residents.Length} own, {all.Guests.Length} guests"); head = null;
    }
}

/// <summary>Names of lives that are easy to read.</summary>
public static class Lives { public static string N(int n) => new Guid(n, 0, 0, new byte[8]).ToString(); public static readonly string L1 = N(1), L2 = N(2), L3 = N(3); }
