using System.Text;
using System.Text.Json.Nodes;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>What a city says of itself, its hourly word, and the PC of a player that says where he plays.</summary>
public sealed class Words(Shared s) : Backend(s)
{
    static Task<Said<Yes>> Word(Client c, City city, string life, long n, long change, string sum = "abc") => c.Post<Yes>("/v1/word", new WordAsk(life, n, change, sum), city.Auth);
    Task<Said<Yes>> Word(City city, string life, long n, long change, string sum = "abc") => Word(C, city, life, n, change, sum);
    static string Life() => Guid.NewGuid().ToString();

    [Fact] public async Task SaysOfItself()
    {
        var city = await C.NewCity(await Somebody()); var end = Stack.Now.AddDays(3).ToUnixTimeSeconds(); var ask = new AliveAsk(7777, 3, 64, "0.1", null, "set-12", 41, Labels.Mods | Labels.HasGoods | 1 << 12, "Käthe & Söhne", end, CityStates.Trial);
        Say.Yes(await C.Post<AliveAnswer>("/v1/alive", ask, city.Auth)); CityRow? r = null; await Later.Until(async () => (r = (await C.Cities()).FirstOrDefault(x => x.Community == city.Id)) != null);
        Assert.Equal(("set-12", 41, 4096 + 128 + 1, "Käthe & Söhne", end, CityStates.Trial), (r!.Set, r.Network, r.Labels, r.By, r.Until, r.State));
        foreach (var bad in new[] { ask with { Set = new('x', 41) }, ask with { Version = "a\nb" }, ask with { Network = -1 }, ask with { Labels = 65536 }, ask with { Until = 0 }, ask with { Until = long.MaxValue }, ask with { State = 0 }, ask with { State = 5 } })
            Say.Is(Refusals.BadRequest, await C.Post<AliveAnswer>("/v1/alive", bad, city.Auth));
        // his own words may be too long, or hold anything
        foreach (var (by, shown) in new[] { (new string('x', 41), null), ("a\nb", null), ("\ud83d\ude00 Ana", "\ud83d\ude00 Ana") }) { Say.Yes(await C.Post<AliveAnswer>("/v1/alive", ask with { By = by }, city.Auth)); await Later.Until(async () => (await C.Cities()).FirstOrDefault(x => x.Community == city.Id) is { } r && r.By == shown, 20); }
        // a program that knows nothing of all this
        Say.Yes(await city.Alive()); await Later.Until(async () => (await C.Cities()).FirstOrDefault(x => x.Community == city.Id) is { Set: null, Labels: 0, By: null, Until: null, State: CityStates.Open });
    }
    /// <summary>The longest rows there can be: the list stays below what a signed text may have.</summary>
    [Fact] public void ListFits()
    {
        var wide = new string('ä', 40); var rows = Enumerable.Range(0, 1000).Select(i => new CityRow(Guid.NewGuid().ToString(), wide, new('k', 124), ["ip:[2001:db8:1111:2222:3333:4444:5555:6666]:65534", "relay:18446744073709551615"], 1000 - i, 1000, wide, wide, int.MaxValue, Labels.All, wide, 253402300799, 4)).ToArray();
        var some = Online.Communities.Places.Fitting(rows); Assert.InRange(some.Length, 500, 999); Assert.Equal(rows.Take(some.Length), some);
        var body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new CitiesBody("w", 1, 1, some), Json.Default.CitiesBody); Assert.True(Paper.Text(body).Length + 300 < Signed.MaxLength, $"{body.Length} bytes");
        Assert.Equal(3, Online.Communities.Places.Fitting(rows[..3]).Length);
    }
    [Fact] public async Task OnlyForward()
    {
        var city = await C.NewCity(await Somebody()); var a = Life(); foreach (var x in await AtOnce(8, _ => Word(city, a, 1, 100))) Say.Yes(x);
        Assert.Equal(1, await Stack.Ask<long>($"select count(*) from shell.journal where kind = 'word' and body::text like '%{city.Id}%'"));
        // the same number with other words, a smaller number, an earlier change: its disk was put back
        Say.Is(Refusals.SetBack, await Word(city, a, 1, 101)); Say.Is(Refusals.SetBack, await Word(city, a, 1, 100, "abd")); Say.Yes(await Word(city, a, 5, 200)); Say.Is(Refusals.SetBack, await Word(city, a, 4, 300)); Say.Is(Refusals.SetBack, await Word(city, a, 1, 100)); Say.Is(Refusals.SetBack, await Word(city, a, 6, 199)); Say.Is(Refusals.SetBack, await Word(city, a, 6, 200, "abd"));
        // a no changes nothing; nothing has happened in the city for an hour
        Say.Yes(await Word(city, a, 5, 200)); Say.Yes(await Word(city, a, 6, 200));
        // two that were copied from each other say different things in the same moment: one of them hears it
        var two = await Task.WhenAll(Word(city, a, 7, 210, "left"), Word(city, a, 7, 210, "right")); Assert.Equal([null, Refusals.SetBack], two.Select(x => x.Refusal).OrderBy(x => x));
        foreach (var (n, change, sum) in new[] { (0L, 1L, "a"), (8, -1, "a"), (8, 999, ""), (8, 999, "a b"), (8, 999, new string('a', 65)), (long.MaxValue, 999, "a"), (1_000_008, 999, "a") }) Say.Is(Refusals.BadRequest, await Word(city, a, n, change, sum)); Say.Is(Refusals.BadRequest, await Word(city, "x", 8, 999));
        // another community has numbers of its own
        Say.Yes(await Word(await C.NewCity(await Somebody()), Life(), 1, 1));
    }
    [Fact] public async Task AfterItWasPutBack()
    {
        var city = await C.NewCity(await Somebody()); string a = Life(), b = Life(); Say.Yes(await Word(city, a, 1, 100)); Say.Yes(await Word(city, a, 2, 200));
        var know = (await C.Post<KnowAnswer>("/v1/trips/know", new KnowAsk(b, a), city.Auth)).Ok; Assert.Equal(new WordAsk(a, 2, 200, "abc"), know.Last);
        // the older life is over; the new one goes on with the numbers, from an earlier change
        Say.Is(Refusals.OldLife, await Word(city, a, 3, 300)); Say.Is(Refusals.SetBack, await Word(city, b, 2, 150)); Say.Yes(await Word(city, b, 3, 150)); Say.Is(Refusals.SetBack, await Word(city, b, 4, 149));
        Assert.Null((await C.Post<KnowAnswer>("/v1/trips/know", new KnowAsk(Life(), null), (await C.NewCity(await Somebody())).Auth)).Ok.Last);
    }
    /// <summary>WORD-4: the city falls over right after a departure, and a copy from before it is put back. One of two things says so before it opens.</summary>
    [Fact] public async Task PutBackAfterADeparture()
    {
        var l = await Land.Make(C, Environment.TickCount, 2, 4); var home = l.Towns[0]; await home.Word(); var copy = home.D.Copy(); await home.Leave(l.Towns[1], [l.Person(0, 0)]);
        Task<Said<WorkAnswer>> Work() => C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(copy.Life), l.Doors[0].Auth); Task<Said<Yes>> Old() => Word(l.Doors[0], copy.Life, 1, copy.Change, copy.Sum);
        // nobody has decided yet, and the old word is still good: but there is a call that this disk does not know. The healthy one knows it, also when it has heard the answer
        Say.Yes(await Old()); Assert.Empty((await Work()).Ok.Answers); Assert.Equal(home.D.Outs.Keys, (await Work()).Ok.Calls); Assert.Empty(copy.Outs); await l.Towns[1].Work(); await l.Towns[1].Work(); await home.Repeat(); Assert.Empty(home.D.Outs); Assert.Equal(home.D.Told, (await Work()).Ok.Calls);
        // the new word was not said yet: the old one is still good, but there is an answer to a call that this disk does not know
        Say.Yes(await Old()); Assert.Single((await Work()).Ok.Answers);
        // it was said, and then done: nothing waits any more, but the old word is behind
        await home.Word(); await home.Work(); await home.Work(); Assert.Empty((await Work()).Ok.Calls); Say.Is(Refusals.SetBack, await Old());
        // the next departure waits, and a copy is put back: its new life hears of no call of the older one
        await home.Leave(l.Towns[1], [home.D.Own.First(p => p.Value.State == Town.At.Here).Key]); Assert.Single((await Work()).Ok.Calls); home.PutBack(copy); while (home.D.Know != null) await home.Asks(); Assert.Empty((await C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(home.D.Life), l.Doors[0].Auth)).Ok.Calls);
    }
    [Fact] public async Task HisOwnPcSaysIt()
    {
        var p = await Somebody(); var eve = await Somebody(); var city = await C.NewCity(await Somebody()); var pass = (await C.Pass(p, city.Id)).Ok.Pass; Task<Said<PlayingAnswer>> Plays(Person who, string text) => C.As<PlayingAnswer>(who, "/v1/playing", new PlayingAsk(text));
        Assert.Equal(300, (await Plays(p, pass)).Ok.NextSeconds); Say.Is(Refusals.NotYours, await Plays(eve, pass)); foreach (var bad in new[] { "", "a.b.c", pass[..^2] }) Say.Is(Refusals.PassBad, await Plays(p, bad));
        string As(string file, string kid, Action<JsonObject> change) { var b = JsonNode.Parse(Paper.Bytes(pass.Split('.')[1])!)!.AsObject(); change(b); return Stack.SignWith(file, Kinds.Pass, kid, Encoding.UTF8.GetBytes(b.ToJsonString())); }
        Say.Yes(await Plays(p, As("pass-k1.pem", "k1", _ => { }))); Say.Is(Refusals.PassOld, await Plays(p, As("pass-k1.pem", "k1", b => b["exp"] = (long)b["nbf"]! + 1 - 86400))); Say.Is(Refusals.PassBad, await Plays(p, As("pass-k1.pem", "k1", b => b["iss"] = "another")));
        Say.Is(Refusals.PassKeyUnknown, await Plays(p, As("seatpass-s1.pem", "s1", _ => { })));
        // another city that knows him, but under another number
        var other = await C.NewCity(await Somebody()); Say.Yes(await C.Pass(p, other.Id)); Say.Is(Refusals.NotYours, await Plays(p, As("pass-k1.pem", "k1", b => b["aud"] = other.Id)));
    }
}

public sealed class WordsAlone
{
    [Fact] public async Task NotTooOften()
    {
        await using var o = await Own.Make(new() { ["WordSeconds"] = "10" }); var c = o.C; var city = await c.NewCity(await c.Enter("kim")); var life = Guid.NewGuid().ToString(); Task<Said<Yes>> Word(long n) => c.Post<Yes>("/v1/word", new WordAsk(life, n, n, "x"), city.Auth);
        Say.Yes(await Word(1)); Say.Is(Refusals.SlowDown, await Word(2)); Say.Yes(await Word(1)); await c.MoveClock(TimeSpan.FromSeconds(11)); Say.Yes(await Word(2)); Assert.Equal(2, await o.Stack.Ask<long>("select count(*) from shell.journal where kind = 'word'"));
    }
    /// <summary>Put back from a copy that is older than the word, we still notice a city that was put back.</summary>
    [Fact] public async Task WeWerePutBack()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); var city = await c.NewCity(await c.Enter("kim")); var life = Guid.NewGuid().ToString(); Task<Said<Yes>> Word(long n, long change) => c.Post<Yes>("/v1/word", new WordAsk(life, n, change, "x"), city.Auth);
        Say.Yes(await Word(1, 10)); s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); Say.Yes(await Word(2, 20)); Say.Yes(await Word(3, 30));
        s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        // the older disk speaks first: only what the journal brought back can tell
        Say.Is(Refusals.SetBack, await Word(2, 20)); Say.Is(Refusals.SetBack, await Word(4, 29)); Say.Yes(await Word(3, 30)); Say.Yes(await Word(4, 40));
    }
}
