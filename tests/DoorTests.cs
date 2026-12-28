using System.Diagnostics;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

public sealed class Door(Shared s) : Backend(s)
{
    [Fact] public async Task TwoHundredFirstLogins()
    {
        var name = Name(); var all = await AtOnce(200, async _ => { var p = new Person(name); Say.Yes(await C.TryEnter(p)); return (await C.Me(p)).Ok.Account; });
        Assert.Single(all.Distinct());
        Assert.Equal(1, await Stack.Ask<long>($"select count(*) from door.login where \"ProviderKey\" = '{name}'"));
        // and no account that no login leads to
        Assert.Equal(0, await Stack.Ask<long>("select count(*) from door.account a where not exists (select from door.login l where l.\"UserId\" = a.\"Id\")"));
    }
    [Fact] public async Task TicketBad()
    {
        var c = (await C.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge; var good = C.Ticket(Name(), c);
        foreach (var bad in new[] { "", "x", good[..^2], good[..20] + (good[20] == 'A' ? 'B' : 'A') + good[21..], new string('A', 5000), C.Ticket(Name(), "not ours"), C.Ticket(Name(), c[..^3] + "AAA") }) Say.Is(Refusals.TicketBad, await C.WithTicket(bad));
        Say.Yes(await C.WithTicket(good));
    }
    [Fact] public async Task TicketOfAnotherGame()
    {
        var c = (await C.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge;
        Say.Is(Refusals.WrongGame, await C.WithTicket(C.Ticket(Name(), c, app: 481)));
        Say.Is(Refusals.WrongGame, await C.WithTicket(C.Ticket(Name(), c, owns: false)));
    }
    [Fact] public async Task TicketOld()
    {
        var c = (await C.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge;
        Say.Is(Refusals.TicketOld, await C.WithTicket(C.Ticket(Name(), c, at: Stack.Now.AddMinutes(-6))));
        Say.Is(Refusals.TicketOld, await C.WithTicket(C.Ticket(Name(), c, at: Stack.Now.AddMinutes(6))));
    }
    [Fact] public async Task TicketUsed()
    {
        var name = Name(); var t = C.Ticket(name, (await C.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge);
        var all = await AtOnce(40, _ => C.WithTicket(t));
        Assert.Equal(1, all.Count(a => a.No == null)); Assert.All(all.Where(a => a.No != null), a => Say.Is(Refusals.TicketUsed, a));
    }
    [Fact] public async Task SlowSenderHoldsNothing()
    {
        await using var o = await Own.Make(new() { ["Connections"] = "2" }); var p = await o.C.Enter(Name()); var slow = new List<System.Net.Sockets.TcpClient>();
        try
        {
            for (var i = 0; i < 8; i++)
            {
                var s = new System.Net.Sockets.TcpClient("127.0.0.1", o.Stack.Ports[0]); slow.Add(s);
                await s.GetStream().WriteAsync("POST /v1/token HTTP/1.1\r\nHost: x\r\nContent-Type: application/x-www-form-urlencoded\r\nContent-Length: 500\r\n\r\ngrant_type="u8.ToArray());
            }
            await Task.Delay(500); for (var i = 0; i < 5; i++) Say.Yes(await o.C.Me(p, "a")); Say.Yes(await o.C.Ban(p.Account));
        }
        finally { foreach (var s in slow) s.Dispose(); }
    }
    [Fact] public async Task RefreshAnswerLost()
    {
        var p = await Somebody(); var old = p.Refresh;
        Say.Yes(await C.Again(old));                                  // this answer never arrived
        Say.Yes(Client.Keep(p, await C.Again(old))); Say.Yes(await C.Me(p));
        Say.Yes(Client.Keep(p, await C.Again(p.Refresh))); Say.Yes(await C.Me(p));
    }
    [Fact] public async Task ThiefWithinGrace()
    {
        var p = await Somebody(); var old = p.Refresh; var thief = new Person("thief");
        Say.Yes(Client.Keep(p, await C.Again(old))); Say.Yes(Client.Keep(thief, await C.Again(old)));
        // the owner's token was taken back: showing it ends the session for both
        Say.Is(Refusals.SessionOver, await C.Again(p.Refresh)); Say.Is(Refusals.SessionOver, await C.Me(thief)); Say.Is(Refusals.SessionOver, await C.Me(p)); Say.Is(Refusals.SessionOver, await C.Again(thief.Refresh));
    }
    [Fact] public async Task ThiefWithTheNextToken()
    {
        // R0 gives R1, R1 gives R2; then R0 is shown again within its 60 seconds: nothing that came out of it may live on
        var p = await Somebody(); var r0 = p.Refresh; Say.Yes(Client.Keep(p, await C.Again(r0))); var r1 = p.Refresh; Say.Yes(Client.Keep(p, await C.Again(r1))); Say.Yes(await C.Again(r0)); Say.Is(Refusals.SessionOver, await C.Again(r1));
    }
    [Fact] public async Task OddForms()
    {
        Say.Is(Refusals.BadRequest, await C.Send<TokenAnswer>(HttpMethod.Post, "/v1/token/", () => new FormUrlEncodedContent([new("grant_type", Grants.Refresh)])));
        Say.Is(Refusals.BadRequest, await C.Send<TokenAnswer>(HttpMethod.Post, "/v1/token", () => new FormUrlEncodedContent(Enumerable.Range(0, 1500).Select(i => new KeyValuePair<string, string>("a" + i, "")))));
        Say.Is(Refusals.BadRequest, await C.Send<TokenAnswer>(HttpMethod.Post, "/v1/token", () => new FormUrlEncodedContent([new(new string('k', 3000), "x")])));
    }
    [Fact] public async Task RefreshAtOnce()
    {
        // however many ask at the same moment: at most one new token is still good afterwards (OneLiving of door.qnt)
        // its own backend: this client does not try again, so nobody else may make it wait
        await using var o = await Own.Make(); var c = new Client(o.Stack);
        for (var round = 0; round < 12; round++)
        {
            // and none of them is turned away: they wait for each other
            var p = await o.C.Enter(Name()); foreach (var a in await AtOnce(12, _ => c.Again(p.Refresh))) Say.Yes(a);
            Assert.Equal(1, await o.Stack.Ask<long>($"select count(*) from door.\"OpenIddictTokens\" where \"Subject\" = '{p.Account}' and \"Status\" = 'valid'"));
        }
    }
    [Fact] public async Task LogoutIsNow()
    {
        var name = Name(); var here = await C.Enter(name); var there = await C.Enter(name);
        Say.Yes(await C.As<Yes>(here, "/v1/logout"));
        foreach (var copy in Stack.Copies) Say.Is(Refusals.SessionOver, await C.Me(here, copy));
        Say.Is(Refusals.SessionOver, await C.Again(here.Refresh)); Say.Yes(await C.Me(there));
        Say.Yes(await C.As<Yes>(there, "/v1/logout-all")); Say.Is(Refusals.SessionOver, await C.Me(there)); Say.Is(Refusals.SessionOver, await C.Again(there.Refresh));
        Assert.Equal(here.Account, (await C.Enter(name)).Account);
    }
    [Fact] public async Task ForeignToken()
    {
        var p = await Somebody(); var parts = p.Access.Split('.');
        var none = Paper.Text(System.Text.Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"at+jwt\"}")) + "." + parts[1] + ".";
        foreach (var bad in new[] { "", "x", none, parts[0] + "." + parts[1] + "." + Paper.Text(new byte[64]), p.Refresh }) Say.Is(Refusals.SessionOver, await C.Post<MeAnswer>("/v1/me", null, "Bearer " + bad));
        Say.Is(Refusals.SessionOver, await C.Again(p.Access));
    }
    [Fact] public async Task OnlyHashes()
    {
        var p = await Somebody(); var city = await C.NewCity(p); Say.Is(Refusals.NotYours, await C.NewKey(await Somebody(), city.Id)); Say.Is(Refusals.NotYours, await C.As<Yes>(await Somebody(), "/v1/communities/close", new CommunityAsk(city.Id))); Say.Yes(await city.Alive());
        foreach (var t in await Stack.Tables())
            foreach (var secret in new[] { p.Refresh, p.Access, city.Key })
                Assert.True(await Stack.Ask<long>($"select count(*) from {t} x where strpos(x::text, '{secret}') > 0") == 0, "a secret lies in " + t);
        // what does lie there is worthless as a token
        foreach (var r in await Stack.Rows($"select \"Payload\" as p, \"ReferenceId\" as r from door.\"OpenIddictTokens\" where \"Subject\" = '{p.Account}'"))
        { Say.Is(Refusals.SessionOver, await C.Again((string)r["p"]!)); Say.Is(Refusals.SessionOver, await C.Again((string)r["r"]!)); }
        Say.Yes(await C.Again(p.Refresh));
    }
}

/// <summary>Everything that needs later. One backend, one test after the other.</summary>
public sealed class Later(Later.Place place) : IClassFixture<Later.Place>
{
    public sealed class Place : IAsyncLifetime
    {
        public Own O = null!; public async ValueTask InitializeAsync() => O = await Own.Make(); public ValueTask DisposeAsync() => O.DisposeAsync();
    }
    Client C => place.O.C; Stack Stack => place.O.Stack;
    static string N() => "later-" + Guid.NewGuid().ToString("N")[..10];

    [Fact] public async Task StolenRefresh()
    {
        var p = await C.Enter(N()); var stolen = p.Refresh; Say.Yes(Client.Keep(p, await C.Again(stolen)));
        await C.MoveClock(TimeSpan.FromSeconds(61));
        Say.Yes(await C.Me(p)); Say.Is(Refusals.SessionOver, await C.Again(stolen));                   // the thief is refused ...
        Say.Is(Refusals.SessionOver, await C.Me(p)); Say.Is(Refusals.SessionOver, await C.Again(p.Refresh));   // ... and everybody is out
    }
    [Fact] public async Task RefreshInTime()
    {
        var p = await C.Enter(N()); var old = p.Refresh; Say.Yes(await C.Again(old)); await C.MoveClock(TimeSpan.FromSeconds(55)); Say.Yes(Client.Keep(p, await C.Again(old))); Say.Yes(await C.Me(p));
    }
    [Fact] public async Task WayInLastsFifteenMinutes()
    {
        var p = await C.Enter(N()); await C.MoveClock(TimeSpan.FromMinutes(14)); Say.Yes(await C.Me(p));
        await C.MoveClock(TimeSpan.FromMinutes(2)); Say.Is(Refusals.SessionOver, await C.Me(p)); Say.Yes(Client.Keep(p, await C.Again(p.Refresh))); Say.Yes(await C.Me(p));
    }
    [Fact] public async Task RefreshLastsThirtyDaysFromTheLogin()
    {
        var p = await C.Enter(N());
        for (var i = 0; i < 2; i++) { await C.MoveClock(TimeSpan.FromDays(14.5)); Say.Yes(Client.Keep(p, await C.Again(p.Refresh))); }
        await C.MoveClock(TimeSpan.FromDays(1.1)); Say.Is(Refusals.SessionOver, await C.Again(p.Refresh));
    }
    [Fact] public async Task ChallengeLastsFiveMinutes()
    {
        var c = (await C.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge; await C.MoveClock(TimeSpan.FromSeconds(301)); Say.Is(Refusals.TicketOld, await C.WithTicket(C.Ticket(N(), c)));
    }
    [Fact] public async Task BanEndsByItself()
    {
        var p = await C.Enter(N()); var city = await C.NewCity(await C.Enter(N())); var pass = (await C.Pass(p, city.Id)).Ok.Pass;
        var clock = new Hand(Stack.Now); city.Restart(clock);
        Say.Yes(await C.Ban(p.Account, Stack.Now.AddHours(1))); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, pass)); Say.Is(Refusals.Banned, await C.TryEnter(p));
        await C.MoveClock(TimeSpan.FromMinutes(61)); clock.Go(TimeSpan.FromMinutes(61));
        Assert.Null(city.Join(p, pass));                                // the city asks nobody
        Say.Is(Refusals.SessionOver, await C.Me(p)); Say.Is(Refusals.SessionOver, await C.Again(p.Refresh));    // the old session stays dead (DOOR-7)
        Say.Yes(await C.TryEnter(p)); Say.Yes(await C.Me(p));
    }
    [Fact] public async Task SilentServerLeavesTheList()
    {
        var city = await C.NewCity(await C.Enter(N())); Say.Yes(await city.Alive());
        await Until(async () => await Listed(city.Id)); await C.MoveClock(TimeSpan.FromSeconds(60)); await Task.Delay(TimeSpan.FromSeconds(5.5)); Assert.True(await Listed(city.Id));      // a slow machine has 24 seconds left
        await C.MoveClock(TimeSpan.FromSeconds(40)); await Until(async () => !await Listed(city.Id));
    }
    async Task<bool> Listed(string id) { foreach (var copy in Stack.Copies) if ((await C.Cities(copy)).Any(r => r.Community == id) is var x && copy == "b") return x; return false; }
    internal static async Task Until(Func<Task<bool>> what, int seconds = 15) { var w = Stopwatch.StartNew(); while (!await what()) { Assert.True(w.Elapsed.TotalSeconds < seconds, "did not happen in time"); await Task.Delay(100); } }
    [Fact] public async Task KeptHashIsForgotten()
    {
        var p = await C.Enter(N()); Say.Yes(await C.Delete(p)); var rows = $"select count(*) from door.gone_account where account = '{p.Account}'"; Assert.Equal(1, await Stack.Ask<long>(rows));
        await C.MoveClock(TimeSpan.FromDays(31)); Say.Is(Refusals.NoSuchAccount, await C.Ban(p.Account));
    }
    [Fact] public async Task BanOutlivesTheKeptNumber()
    {
        // banned for good, deleted, and a month later staff find out it was a mistake
        var p = await C.Enter(N()); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Post<Yes>("/staff/delete", new StaffAsk(p.Account, "tester"))); await C.MoveClock(TimeSpan.FromDays(31));
        await Stack.Sql($"delete from door.gone_account where account = '{p.Account}'"); Say.Is(Refusals.Banned, await C.TryEnter(p)); Say.Yes(await C.Unban(p.Account)); Say.Yes(await C.TryEnter(p));
    }
}

/// <summary>A clock moved by hand; what is shown and what has passed are two things.</summary>
public sealed class Hand(DateTimeOffset now) : TimeProvider
{
    long ran; public void Go(TimeSpan by) { now += by; ran += by.Ticks; } public void Set(DateTimeOffset to) => now = to;
    public override DateTimeOffset GetUtcNow() => now; public override long GetTimestamp() => ran; public override long TimestampFrequency => TimeSpan.TicksPerSecond;
}
