using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>SEAT: a second player at one PC, with a code and without a login there.</summary>
public sealed class Seats(Shared s) : Backend(s)
{
    async Task<(Person Ana, Person Cem, City City, Sofa Sofa)> Home() { var ana = await Somebody(); var cem = await Somebody(); var city = await C.NewCity(await Somebody()); await city.Listen(); return (ana, cem, city, new Sofa(C, ana)); }
    async Task<SeatPassAnswer> Paper1(Person who, City city, Sofa sofa) { _ = (await sofa.Show(city)).Ok; Say.Yes(await C.Confirm(who, sofa.Code)); var a = (await sofa.Fetch()).Ok; Assert.Null(city.Gate.TakeKeys(a.Keys!)); return a; }
    static JsonObject Body(string pass) => JsonNode.Parse(Paper.Bytes(pass.Split('.')[1])!)!.AsObject();

    [Fact] public async Task ShownConfirmedAndIn()
    {
        var (_, cem, city, sofa) = await Home(); var shown = (await sofa.Show(city)).Ok; Assert.Matches("^[A-HJ-NP-Z]{2}-[A-HJ-NP-Z]{2}-[2-9]{2}$", shown.Code); Assert.InRange(shown.Until - Stack.Now, TimeSpan.FromMinutes(4.8), TimeSpan.FromMinutes(5.1));
        Assert.Null((await sofa.Fetch()).Ok.Pass); var look = (await C.Look(cem, shown.Code)).Ok; Assert.Equal((city.Id, "Test city"), (look.Community, look.Name)); Assert.Null((await sofa.Fetch()).Ok.Pass);
        // typed as people type; twice is yes twice, and one number
        Say.Yes(await C.Confirm(cem, " " + shown.Code.ToLowerInvariant().Replace("-", " "))); Say.Yes(await C.Confirm(cem, shown.Code)); var a = (await sofa.Fetch()).Ok; var b = (await sofa.Fetch()).Ok; Assert.Equal(Body(a.Pass!).ToJsonString(), Body(b.Pass!).ToJsonString());
        var card = (await C.Pass(cem, city.Id)).Ok; Assert.Equal(card.Person, a.Person); Assert.Equal(city.Open, a.City); Assert.InRange(a.Until!.Value - Stack.Now, TimeSpan.FromHours(11.9), TimeSpan.FromHours(12.1));
        Assert.Null(city.Gate.TakeKeys(a.Keys!)); Assert.Null(sofa.Sit(city, a.Pass!));
        // one coming-in; while his sitting stands also once more, and all this after a restart of the city too
        Assert.Equal(Refusals.SeatPassOver, sofa.Sit(city, a.Pass!)); city.Restart(); Assert.Equal(Refusals.SeatPassOver, sofa.Sit(city, b.Pass!)); Assert.Null(sofa.Sit(city, a.Pass!, stands: true));
        // his own card and key are what they were
        Assert.Null(city.Join(cem, card.Pass)); Assert.Equal(card.Person, (await C.Pass(cem, city.Id)).Ok.Person);
    }
    [Fact] public async Task OnlyForThisPlace()
    {
        var (ana, cem, city, sofa) = await Home(); var a = await Paper1(cem, city, sofa); var other = await C.NewCity(await Somebody()); await other.Listen(); Assert.Null(other.Gate.TakeKeys(a.Keys!));
        var thief = new Sofa(C, ana) { Mark = sofa.Mark }; Assert.Equal(Refusals.PassNotHolder, thief.Sit(city, a.Pass!)); Assert.Equal(Refusals.PassNotHolder, sofa.Sit(city, a.Pass!, as_: new Sofa(C, ana))); Assert.Equal(Refusals.PassOtherServer, sofa.Sit(other, a.Pass!));
        // it is no pass, and a pass is no seat pass
        Assert.Equal(Refusals.PassBad, city.Join(cem, a.Pass!)); Assert.Equal(Refusals.PassBad, sofa.Sit(city, (await C.Pass(cem, city.Id)).Ok.Pass));
        // signed by the key of another kind, or without its end or the city's life
        string As(string file, string kid, JsonObject body) => Stack.SignWith(file, Kinds.Seat, kid, Encoding.UTF8.GetBytes(body.ToJsonString()));
        Assert.Equal(Refusals.PassKeyUnknown, sofa.Sit(city, As("pass-k1.pem", "k1", Body(a.Pass!)))); foreach (var field in new[] { "exp", "life", "pc", "pk", "who" }) { var b = Body(a.Pass!); b.Remove(field); Assert.Equal(Refusals.PassBad, sofa.Sit(city, As("seatpass-s1.pem", "s1", b))); }
        var early = Body(a.Pass!); early["iat"] = (long)early["iat"]! + 3600; Assert.Equal(Refusals.PassEarly, sofa.Sit(city, As("seatpass-s1.pem", "s1", early))); var old = Body(a.Pass!); old["exp"] = (long)old["iat"]! + 0; Assert.Equal(Refusals.PassOld, sofa.Sit(city, As("seatpass-s1.pem", "s1", old)));
        // the city was put back from a copy: its sittings are gone, and so is every paper for them
        var was = city.Life; city.Life = Guid.NewGuid().ToString("N"); Assert.Equal(Refusals.SeatPassOver, sofa.Sit(city, a.Pass!)); city.Life = was; Assert.Null(sofa.Sit(city, a.Pass!));
    }
    [Fact] public async Task NumbersRise()
    {
        var (ana, cem, city, sofa) = await Home(); var one = await Paper1(cem, city, sofa); var two = await Paper1(cem, city, new Sofa(C, ana) { Mark = sofa.Mark }); Assert.True((long)Body(two.Pass!)["num"]! > (long)Body(one.Pass!)["num"]!);
        // the newer one was used: the older, never used, does not count any more
        var second = new Sofa(C, ana); var three = await Paper1(cem, city, second); Assert.Null(second.Sit(city, three.Pass!)); Assert.Equal(Refusals.SeatPassOver, sofa.Sit(city, one.Pass!)); Assert.Equal(Refusals.SeatPassOver, sofa.Sit(city, one.Pass!, stands: true));
        // many confirm at once: never the same number twice
        var sofas = Enumerable.Range(0, 6).Select(_ => new Sofa(C, ana)).ToArray(); foreach (var x in sofas) _ = (await x.Show(city)).Ok; await Task.WhenAll(sofas.Select(async x => Say.Yes(await C.Confirm(cem, x.Code))));
        var all = new List<long>(); foreach (var x in sofas) all.Add((long)Body((await x.Fetch()).Ok.Pass!)["num"]!); Assert.Equal(6, all.Distinct().Count());
    }
    [Fact] public async Task FirstOneCounts()
    {
        var (ana, _, city, sofa) = await Home(); _ = (await sofa.Show(city)).Ok; var many = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Somebody())); var said = await Task.WhenAll(many.Select(p => C.Confirm(p, sofa.Code)));
        var won = many[Array.FindIndex(said, x => x.No == null)]; Assert.Equal(5, said.Count(x => x.Refusal == Refusals.NoSuchCode)); Assert.Equal((await C.Pass(won, city.Id)).Ok.Person, (await sofa.Fetch()).Ok.Person);
        // nobody else fetches it, she herself is not her own guest, and a new code ends the open one
        var eve = await Somebody(); Say.Is(Refusals.NoSuchCode, await C.As<SeatPassAnswer>(eve, "/v1/seat/pass", new SeatPassAsk(sofa.Number))); var next = new Sofa(C, ana); _ = (await next.Show(city)).Ok; Say.Is(Refusals.BadRequest, await C.Confirm(ana, next.Code));
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => next.Show(city))); Assert.Equal(1, await Stack.Ask<long>($"select count(*) from seats.code where by = '{ana.Account}' and who is null"));
        _ = (await next.Show(city)).Ok; var was = next.Code; _ = (await next.Show(city)).Ok; Say.Is(Refusals.NoSuchCode, await C.Confirm(eve, was)); Say.Yes(await C.Confirm(eve, next.Code));
        foreach (var bad in new[] { "", "short", new string('G', 32) }) Say.Is(Refusals.BadRequest, await C.As<SeatCodeAnswer>(ana, "/v1/seat/code", new SeatCodeAsk(city.Id, ana.PublicKey(city.Id), bad, city.Life)));
    }
    [Fact] public async Task WrongCodes()
    {
        var (_, cem, city, sofa) = await Home(); _ = (await sofa.Show(city)).Ok; var wrong = sofa.Code[..^2] + (sofa.Code.EndsWith("22") ? "33" : "22");
        // also all at once: five are looked up, not more; then the right one does not help him either, but everybody else
        var all = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? C.Confirm(cem, wrong).ContinueWith(x => x.Result.Refusal) : C.Look(cem, wrong).ContinueWith(x => x.Result.Refusal))); Assert.Equal((5, 7), (all.Count(x => x == Refusals.NoSuchCode), all.Count(x => x == Refusals.TooMany)));
        var no = await C.Confirm(cem, sofa.Code); Say.Is(Refusals.TooMany, no); Assert.InRange(no.No!.RetryAfter!.Value, 500, 601); Say.Yes(await C.Confirm(await Somebody(), sofa.Code));
        await Stack.Sql($"update seats.wrong set at = at - interval '10 minutes' where account = '{cem.Account}'"); _ = (await sofa.Show(city)).Ok; Say.Yes(await C.Confirm(cem, sofa.Code));
        // a code of five minutes ago
        var late = new Sofa(C, await Somebody()); _ = (await late.Show(city)).Ok; await Stack.Sql($"update seats.code set until = until - interval '5 minutes' where id = '{late.Number}'"); Say.Is(Refusals.NoSuchCode, await C.Confirm(cem, late.Code)); Say.Is(Refusals.NoSuchCode, await late.Fetch());
    }
    [Fact] public async Task BannedOrGone()
    {
        var (ana, cem, city, sofa) = await Home(); var a = await Paper1(cem, city, sofa); var open = new Sofa(C, ana); _ = (await open.Show(city)).Ok; Say.Yes(await C.Confirm(cem, open.Code)); Say.Yes(await C.Ban(cem.Account));
        // no paper after the ban, and the one he has does not help: he was never here with a pass, and the ban reaches the city all the same
        Say.Is(Refusals.NoSuchCode, await open.Fetch()); await city.Listen(); Assert.Equal(Refusals.Banned, sofa.Sit(city, a.Pass!)); Say.Yes(await C.Unban(cem.Account)); await city.Listen(); Assert.Null(sofa.Sit(city, a.Pass!));
        Say.Yes(await C.TryEnter(cem)); var last = await Paper1(cem, city, sofa); var one = new Sofa(C, ana); _ = (await one.Show(city)).Ok; Say.Yes(await C.Confirm(cem, one.Code)); Say.Yes(await C.Delete(cem)); Say.Is(Refusals.NoSuchCode, await one.Fetch()); await city.Listen(); Assert.Equal(Refusals.Gone, sofa.Sit(city, last.Pass!));
        foreach (var t in new[] { "code", "wrong", "number" }) Assert.Equal(0, await Stack.Ask<long>($"select count(*) from seats.{t} x where strpos(x::text, '{cem.Account}') > 0"));
    }
}

public sealed class SeatsAlone
{
    /// <summary>We are put back from an older copy: his number in the city is the same, and a paper of before does not count where we have been heard since.</summary>
    [Fact] public async Task AfterARestore()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); var ana = await c.Enter("ana-" + Guid.NewGuid().ToString("N")[..10]); var cem = await c.Enter("cem-" + Guid.NewGuid().ToString("N")[..10]); var city = await c.NewCity(ana); await city.Listen();
        var shown = new Sofa(c, ana); _ = (await shown.Show(city)).Ok; s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        var sofa = new Sofa(c, ana); async Task<SeatPassAnswer> Get(Sofa f) { _ = (await f.Show(city)).Ok; Say.Yes(await c.Confirm(cem, f.Code)); var a = (await f.Fetch()).Ok; city.Gate.TakeKeys(a.Keys!); return a; }
        var before = await Get(sofa); Assert.Null(sofa.Sit(city, before.Pass!)); var unused = new Sofa(c, ana); var kept = await Get(unused);
        // his number is not in the journal yet: no paper
        var third = new Sofa(c, ana); var two = await c.NewCity(ana); _ = (await third.Show(two)).Ok; s.JournalAway(true); Say.Is(Refusals.JournalAway, await c.Confirm(cem, third.Code)); Say.Is(Refusals.JournalAway, await third.Fetch()); s.JournalAway(false); await Later.Until(async () => (await third.Fetch()).No == null, 20); Say.Yes(await c.Confirm(cem, shown.Code));
        s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        Say.Yes(await c.TryEnter(ana)); Say.Yes(await c.TryEnter(cem)); await city.Listen(); Assert.Equal(Refusals.SeatPassOver, unused.Sit(city, kept.Pass!));
        Say.Is(Refusals.NoSuchCode, await c.Confirm(await c.Enter("eve-" + Guid.NewGuid().ToString("N")[..10]), shown.Code)); var next = new Sofa(c, ana); var after = await Get(next); Assert.Equal(before.Person, after.Person); Assert.Null(next.Sit(city, after.Pass!));
        // somebody had our newest key and wrote a huge number; the key is withdrawn, and its number with it, but not the numbers of the other key
        s.NewKey(Kinds.Seat, "s2"); await Later.Until(async () => { await city.Listen(); return city.Gate.Memory().Keys.Text == s.KeysNow; }, 20); var body = JsonNode.Parse(Paper.Bytes(after.Pass!.Split('.')[1])!)!.AsObject(); body["num"] = long.MaxValue - 1; Assert.Null(next.Sit(city, s.SignWith("seatpass-s2.pem", Kinds.Seat, "s2", Encoding.UTF8.GetBytes(body.ToJsonString()))));
        s.WithdrawKey("s2"); await Later.Until(async () => { await city.Listen(); return city.Gate.Memory().Keys.Text == s.KeysNow; }, 20); Assert.Equal(Refusals.SeatPassOver, next.Sit(city, after.Pass!)); await Task.Delay(6000);
        var fresh = new Sofa(c, ana); var real = await Get(fresh); city.Restart(); Assert.Null(fresh.Sit(city, real.Pass!));
    }
}
