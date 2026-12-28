using Online.Contract;
using Online.Kit;
using static Online.Tests.Lives;

namespace Online.Tests;

public sealed class Bans(Shared s) : Backend(s)
{
    [Fact] public async Task EveryUse()
    {
        var p = await Somebody(); var city = await C.NewCity(await Somebody()); Say.Yes(await C.Ban(p.Account));
        foreach (var copy in Stack.Copies) Say.Is(Refusals.Banned, await C.Me(p, copy));
        Say.Is(Refusals.Banned, await C.Pass(p, city.Id)); Say.Is(Refusals.Banned, await C.Register(p, "City")); Say.Is(Refusals.Banned, await C.Delete(p)); Say.Is(Refusals.Banned, await C.TryEnter(p)); Say.Is(Refusals.Banned, await C.Again(p.Refresh));
    }
    [Fact] public async Task Says()
    {
        var p = await Somebody(); var c = Guid.NewGuid(); var until = Stack.Now.AddDays(3); Say.Yes(await C.Ban(p.Account, until, c));
        var no = (await C.TryEnter(p)).No!; Assert.Equal(c.ToString(), no.Case); Assert.True((no.Until!.Value - until).Duration() < TimeSpan.FromMilliseconds(1));
        Say.Yes(await C.Ban(p.Account, until.AddDays(1), c));                    // the same one again changes nothing
        Assert.Equal(1, await Stack.Ask<long>($"select count(*) from bans.ban_case where account = '{p.Account}'"));
        Say.Yes(await C.Ban(p.Account)); Assert.Null((await C.TryEnter(p)).No!.Until);
        Say.Is(Refusals.BadRequest, await C.Ban(p.Account, reason: "because")); Say.Is(Refusals.BadRequest, await C.Ban(p.Account, Stack.Now.AddMinutes(-1))); Say.Is(Refusals.NoSuchAccount, await C.Ban(Guid.NewGuid().ToString()));
    }
    [Fact] public async Task LoginDuringBan()
    {
        // whatever the order was: after the "yes" to the ban nobody is in, and what was handed out meanwhile stays dead after the end of the ban
        for (var round = 0; round < 25; round++)
        {
            var name = Name(); var p = await C.Enter(name); var ways = Enumerable.Range(0, 6).Select(_ => new Person(name)).ToArray();
            var enter = ways.Select(w => C.TryEnter(w)).ToArray(); await Task.Delay(round % 5); var ban = C.Ban(p.Account); await Task.WhenAll(enter); Say.Yes(await ban);
            foreach (var w in ways.Where(w => w.Access != "")) Say.Is(Refusals.Banned, await C.Me(w));
            Say.Yes(await C.Unban(p.Account));
            foreach (var w in ways.Where(w => w.Access != "")) { Say.Is(Refusals.SessionOver, await C.Me(w)); Say.Is(Refusals.SessionOver, await C.Again(w.Refresh)); }
        }
    }
    [Fact] public async Task PassDuringBan()
    {
        for (var round = 0; round < 25; round++)
        {
            var p = await Somebody(); var city = await C.NewCity(await Somebody()); await city.Listen(); p.PublicKey(city.Id);
            var pass = C.Pass(p, city.Id); await Task.Delay(round % 4); Say.Yes(await C.Ban(p.Account)); var got = await pass; await city.Listen();
            if (got.No == null) Assert.Equal(Refusals.Banned, city.Join(p, got.Ok.Pass)); else Say.Is(Refusals.Banned, got);
        }
    }
    [Fact] public async Task OldPass()
    {
        var p = await Somebody(); var city = await C.NewCity(await Somebody()); await city.Listen(); var pass = (await C.Pass(p, city.Id)).Ok.Pass; Assert.Null(city.Join(p, pass));
        Say.Yes(await C.Ban(p.Account)); Assert.Null(city.Join(p, pass));         // cut off, it cannot know (72 hours at most)
        await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, pass)); city.Restart(); Assert.Equal(Refusals.Banned, city.Join(p, pass));
        Say.Yes(await C.Unban(p.Account)); await city.Listen(); Assert.Null(city.Join(p, pass));
    }
    [Fact] public async Task DeleteDoesNotHelp()
    {
        // staff delete a banned person at his wish: his login stays shut
        var p = await Somebody(); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Post<Yes>("/staff/delete", new StaffAsk(p.Account, "tester"))); Say.Is(Refusals.Banned, await C.TryEnter(p));
        Say.Yes(await C.Unban(p.Account)); var again = await C.Enter(p.Login); Assert.NotEqual(p.Account, again.Account);
    }
    [Fact] public async Task DeleteFirst()
    {
        var p = await Somebody(); Say.Yes(await C.Delete(p)); var again = await C.Enter(p.Login); Assert.NotEqual(p.Account, again.Account); var city = await C.NewCity(await Somebody()); await city.Listen(); var pass = (await C.Pass(again, city.Id)).Ok.Pass;
        Say.Yes(await C.Ban(p.Account)); Say.Is(Refusals.Banned, await C.Me(again)); Say.Is(Refusals.Banned, await C.TryEnter(again)); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(again, pass));
        Say.Yes(await C.Unban(p.Account)); Say.Yes(await C.TryEnter(again)); await city.Listen(); Assert.Null(city.Join(again, pass));
    }
    [Fact] public async Task DeleteTwice()
    {
        var name = Name(); var one = await C.Enter(name); Say.Yes(await C.Delete(one)); var two = await C.Enter(name); Say.Yes(await C.Delete(two)); var three = await C.Enter(name);
        Say.Yes(await C.Ban(one.Account)); Say.Is(Refusals.Banned, await C.Me(three)); Say.Is(Refusals.Banned, await C.TryEnter(three)); Say.Yes(await C.Unban(one.Account)); Say.Yes(await C.TryEnter(three));
    }
    [Fact] public async Task UnbanOfTheOldNumberLeavesTheNewBan()
    {
        var name = Name(); var one = await C.Enter(name); Say.Yes(await C.Delete(one)); var two = await C.Enter(name); Say.Yes(await C.Delete(two)); Say.Yes(await C.Ban(two.Account));
        Say.Yes(await C.Unban(one.Account)); Say.Is(Refusals.Banned, await C.TryEnter(new Person(name))); Say.Yes(await C.Unban(two.Account)); Say.Yes(await C.TryEnter(new Person(name)));
    }
    [Fact] public async Task UnbanOfTheNewNumberLeavesTheOldBan()
    {
        // he deleted himself, came back, was banned under the old number; then the new number is deleted by staff and freed
        var name = Name(); var one = await C.Enter(name); Say.Yes(await C.Delete(one)); var two = await C.Enter(name); Say.Yes(await C.Ban(one.Account)); Say.Yes(await C.Post<Yes>("/staff/delete", new StaffAsk(two.Account, "tester")));
        await C.Unban(two.Account); Say.Is(Refusals.Banned, await C.TryEnter(new Person(name))); Say.Yes(await C.Unban(one.Account)); Say.Yes(await C.TryEnter(new Person(name)));
    }
    [Fact] public async Task LateUnban()
    {
        // the answer to the unban was lost; it is sent again after a new ban
        var p = await Somebody(); var request = Guid.NewGuid(); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Unban(p.Account, request)); Say.Yes(await C.TryEnter(p)); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Unban(p.Account, request)); Say.Is(Refusals.Banned, await C.TryEnter(p));
        var q = await Somebody(); request = Guid.NewGuid(); Say.Yes(await C.Unban(q.Account, request)); Say.Yes(await C.Ban(q.Account)); Say.Yes(await C.Unban(q.Account, request)); Say.Is(Refusals.Banned, await C.TryEnter(q));
    }
    [Fact] public async Task ShorterBanLeavesTheLonger()
    {
        // for good, then a day for something else: the longer one counts, and the servers hear that one; also when the day was put on his old number
        var name = Name(); var one = await C.Enter(name); Say.Yes(await C.Delete(one)); var two = await C.Enter(name); var city = await C.NewCity(await Somebody()); _ = (await C.Pass(two, city.Id)).Ok; var day = Stack.Now.AddDays(1);
        Say.Yes(await C.Ban(two.Account)); Say.Yes(await C.Ban(two.Account, day)); Say.Yes(await C.Ban(one.Account, day)); Assert.Null((await C.TryEnter(two)).No!.Until); Assert.All((await city.Read("0")).Orders, n => Assert.Null(n.Until));
        // the long one is lifted: the day on the old number still holds him
        Say.Yes(await C.Unban(two.Account)); Assert.Equal(day.ToUnixTimeSeconds(), (await C.TryEnter(two)).No!.Until!.Value.ToUnixTimeSeconds()); var last = (await city.Read("0")).Orders[^1]; Assert.Equal(NewsKinds.Banned, last.Kind); Assert.NotNull(last.Until);
        Say.Yes(await C.Unban(one.Account)); Say.Yes(await C.TryEnter(two)); Assert.Equal(NewsKinds.Unbanned, (await city.Read("0")).Orders[^1].Kind);
    }
    [Fact] public async Task LateBan()
    {
        // the answer to the ban was lost; he was freed, deleted himself and came back before it was sent again
        var p = await Somebody(); var request = Guid.NewGuid(); Say.Yes(await C.Ban(p.Account, null, request)); Say.Yes(await C.Unban(p.Account)); Say.Yes(await C.TryEnter(p)); Say.Yes(await C.Delete(p)); var again = await C.Enter(p.Login);
        Say.Yes(await C.Ban(p.Account, null, request)); Say.Yes(await C.Me(again));
        // the number of a done ban with another account is no "yes"
        Say.Is(Refusals.BadRequest, await C.Ban(again.Account, null, request)); Say.Is(Refusals.BadRequest, await C.Unban(p.Account, request)); Say.Yes(await C.Me(again));
    }
    [Fact] public async Task BansOnOldAndNewNumberAtOnce()
    {
        // both lead to one login and one account; whoever is first, neither may block the other for good or get lost. Its own backend: c does not try again
        await using var o = await Own.Make(); var c = new Client(o.Stack);
        for (var round = 0; round < 10; round++)
        {
            var name = Name(); var one = await o.C.Enter(name); Say.Yes(await o.C.Delete(one)); var two = await o.C.Enter(name); foreach (var a in await AtOnce(6, i => c.Ban(i % 2 == 0 ? one.Account : two.Account))) Say.Yes(a);
            foreach (var a in await AtOnce(2, i => c.Unban(i == 0 ? one.Account : two.Account))) Say.Yes(a); Say.Yes(await o.C.TryEnter(two));
        }
    }
    [Fact] public async Task FirstLoginsDuringBanAndDeletion()
    {
        // two first logins at once; whoever comes second must see what happened to the account of the first
        for (var round = 0; round < 15; round++)
        {
            var name = Name(); var ways = Enumerable.Range(0, 4).Select(_ => new Person(name)).ToArray(); var enter = ways.Select(w => C.TryEnter(w)).ToArray(); var first = await await Task.WhenAny(enter); Say.Yes(first);
            var account = (await C.Post<MeAnswer>("/v1/me", null, "Bearer " + first.Ok.AccessToken)).Ok.Account; Say.Yes(await C.Ban(account)); Say.Yes(await C.Post<Yes>("/staff/delete", new StaffAsk(account, "tester"))); await Task.WhenAll(enter);
            foreach (var w in ways.Where(w => w.Access != "")) Say.Is(Refusals.SessionOver, await C.Me(w)); Say.Is(Refusals.Banned, await C.TryEnter(new Person(name)));
        }
    }
    [Fact] public async Task Owner()
    {
        var p = await Somebody(); var city = await C.NewCity(p); Say.Yes(await city.Alive()); async Task<bool> Listed() => (await C.Cities("a")).Any(r => r.Community == city.Id);
        await Later.Until(Listed); Say.Yes(await C.Ban(p.Account)); await Later.Until(async () => !await Listed()); Say.Yes(await city.News());
    }
}

public sealed class Deletion(Shared s) : Backend(s)
{
    [Fact] public async Task EverywhereAndInNoTable()
    {
        var p = await Somebody(); var owner = await Somebody(); var one = await C.NewCity(owner); var two = await C.NewCity(owner); await one.Listen(); var pass = (await C.Pass(p, one.Id)).Ok; var there = (await C.Pass(p, two.Id)).Ok;
        var own = await C.NewCity(p); Say.Yes(await C.As<Yes>(p, "/v1/communities/close", new CommunityAsk(own.Id))); _ = await C.Again(p.Refresh);
        Say.Yes(await C.Delete(p)); Say.Yes(await C.Delete(p));            // twice is yes twice
        Say.Is(Refusals.SessionOver, await C.Me(p)); Say.Is(Refusals.SessionOver, await C.Again(p.Refresh));
        await one.Listen(); Assert.Equal(Refusals.Gone, one.Join(p, pass.Pass)); Assert.Contains((await two.Read("0")).Orders, n => n.Kind == NewsKinds.Gone && n.Who == there.Person);
        foreach (var t in await Stack.Tables())
        {
            Assert.True(await Stack.Ask<long>($"select count(*) from {t} x where strpos(x::text, '{p.Login}') > 0") == 0, "his login lies in " + t);
            if (t is not ("shell.journal" or "door.gone_account")) Assert.True(await Stack.Ask<long>($"select count(*) from {t} x where strpos(x::text, '{p.Account}') > 0") == 0, "his account lies in " + t);
        }
        Assert.NotEqual(p.Account, (await C.Enter(p.Login)).Account);
    }
    [Fact] public async Task Owner()
    {
        var p = await Somebody(); var city = await C.NewCity(p); var no = await C.Delete(p); Say.Is(Refusals.OwnsCommunity, no); Assert.Equal([city.Id], no.No!.Which!); Say.Yes(await C.Me(p));
        // a banned one cannot close it himself: staff delete both
        Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Post<Yes>("/staff/delete", new StaffAsk(p.Account, "tester"))); Say.Is(Refusals.BadKey, await city.Alive());
        Say.Yes(await C.Post<Yes>("/staff/delete", new StaffAsk(p.Account, "tester"))); Say.Is(Refusals.NoSuchAccount, await C.Post<Yes>("/staff/delete", new StaffAsk(Guid.NewGuid().ToString(), "tester")));
    }
}

/// <summary>Every request with every kind of asker. The list comes from the running program: a new request without a line here fails.</summary>
public sealed class Rights(Shared s) : Backend(s)
{
    [Fact] public async Task CellByCell()
    {
        var owner = await Somebody(); var city = await C.NewCity(owner); var shut = await C.NewCity(owner); Say.Yes(await C.As<Yes>(owner, "/v1/communities/close", new CommunityAsk(shut.Id)));
        var victim = (await Somebody()).Account; var key = new Person("x").PublicKey("x");
        object? Body(string path) => path switch
        {
            "/v1/challenge" or "/v1/me" or "/v1/logout" or "/v1/logout-all" => null,
            "/v1/me/delete" => new DeleteAsk(Guid.NewGuid().ToString()), "/v1/me/stay" => new StayAsk("7"), "/staff/stay" => new StaffStayAsk(victim, "7", "t"),
            "/v1/communities/register" => new RegisterAsk(Guid.NewGuid().ToString(), "City", key), "/v1/communities/new-key" => new NewKeyAsk(Guid.NewGuid().ToString(), city.Id), "/v1/communities/close" => new CommunityAsk(city.Id), "/v1/pass" => new PassAsk(city.Id, key),
            "/v1/seat/code" => new SeatCodeAsk(city.Id, key, new('a', 32), new('b', 32)), "/v1/seat/look" or "/v1/seat/confirm" => new SeatAsk("AB-CD-23"), "/v1/seat/pass" => new SeatPassAsk(Guid.NewGuid().ToString()),
            "/v1/looks" => new LooksAsk(city.Id), "/staff/bulk" => new BulkAsk(Guid.NewGuid().ToString(), "a.b.c", "t"), "/staff/place" => new PlaceAsk(Guid.NewGuid().ToString(), city.Id, "t", Back: true),
            "/v1/playing" => new PlayingAsk("x"), "/v1/alive" => new AliveAsk(1, 1, 1, "1"), "/staff/ban" => new BanAsk(Guid.NewGuid().ToString(), victim, "other", null, "t", null), "/staff/unban" => new UnbanAsk(Guid.NewGuid().ToString(), victim, "t"), "/staff/delete" or "/staff/known" => new StaffAsk(victim, "t"),
            "/v1/purse" or "/v1/purse/wares" or "/v1/purse/buy" or "/v1/purse/finish" or "/v1/purse/spend" or "/v1/purse/give-back" or "/v1/purse/seen" or "/v1/purse/share/open" or "/v1/purse/share/join" or "/v1/purse/share/leave" or "/v1/purse/share/close" => null,
            "/v1/trips/leave" or "/v1/trips/reserve" or "/v1/trips/return" or "/v1/trips/work" or "/v1/trips/done" or "/v1/trips/permission" or "/v1/trips/know" or "/v1/trips/know-part" or "/v1/word" or "/v1/trips/home" or "/v1/trips/where" or "/staff/trips/open" or "/staff/end" => null,
            _ => throw new InvalidOperationException("Rights does not know " + path),
        };
        var list = (await C.Get<string[]>("/staff/requests")).Ok; Assert.True(list.Length > 20); var cells = 0;
        foreach (var (who, path) in list.Select(l => l.Split(' ')).Select(l => (l[0], l[1])).Where(l => l.Item2 is not ("/v1/token" or "/staff/clock")))
            foreach (var asker in new[] { "nobody", "player", "banned", "city", "shutcity", "wrongkey", "staff" })
            {
                Person? p = asker is "player" or "banned" ? await Somebody() : null; if (asker == "banned") Say.Yes(await C.Ban(p!.Account));
                var auth = asker switch { "nobody" => "", "player" or "banned" => Client.Bearer(p!), "city" => city.Auth, "shutcity" => shut.Auth, "wrongkey" => $"Server {city.Id}.{shut.Key}", _ => "Staff " + Stack.StaffKey };
                var get = path is "/v1/servers" or "/v1/keys" or "/v1/well" or "/v1/deletion" or "/v1/news" or "/staff/requests";
                var a = get ? await C.Get<string>(path, auth) : await C.Post<string>(path, Body(path), auth); cells++;
                var may = who switch { "Anybody" => true, "Player" => asker is "player" or "banned", "Server" => asker == "city", _ => asker == "staff" };
                var no = a.Refusal is Refusals.SessionOver or Refusals.BadKey; Assert.True(may != no, $"{asker} {path}: {a.Refusal ?? "yes"}, but it is for {who}");
                if (asker == "banned" && who == "Player") Say.Is(Refusals.Banned, a);
                if (asker == "player" && path is "/v1/communities/new-key" or "/v1/communities/close" && asker == "player") Say.Is(Refusals.NotYours, a);
                // from outside, staff requests do not exist, whatever is shown
                if (who == "Staff") { using var h = new HttpClient(); using var q = new HttpRequestMessage(get ? HttpMethod.Get : HttpMethod.Post, Stack.Address("a") + path) { Content = get ? null : new StringContent("{}", null, "application/json") }; q.Headers.TryAddWithoutValidation("Authorization", auth); Assert.Equal(404, (int)(await h.SendAsync(q)).StatusCode); }
            }
        Assert.True(cells > 130);
    }
}

public sealed class Contract(Shared s) : Backend(s)
{
    /// <summary>Rubbish gets a named no, never an error of ours (the client throws at a no without a name).</summary>
    [Fact] public async Task Rubbish()
    {
        var p = await Somebody(); var city = await C.NewCity(p); var list = (await C.Get<string[]>("/staff/requests")).Ok.Select(l => l.Split(' ')).Where(l => l[1] is not ("/v1/logout" or "/v1/logout-all" or "/staff/clock"));
        foreach (var l in list)
        {
            var auth = l[0] switch { "Player" => Client.Bearer(p), "Server" => city.Auth, "Staff" => "Staff " + Stack.StaffKey, _ => null };
            foreach (var body in new[] { "", "{", "null", "[]", "7", "\"x\"", "{\"community\":7}", "{\"community\":null,\"account\":null,\"request\":null,\"name\":null,\"playerKey\":null,\"kid\":null,\"by\":null}", "{\"community\":\"\\u0000\",\"account\":\"' or 1=1\",\"request\":\"x\",\"name\":\"\\u0000abc\",\"playerKey\":\"****\",\"by\":\"\\u0000\",\"kid\":\"\\u0000\"}", "{\"name\":\"" + new string('x', 10_000) + "\"}", "{\"port\":99999999999999}" })
            { var a = await C.Post<string>(l[1], body, auth); if (l[0] != "Anybody" && a.No == null) Assert.True(l[1] is "/v1/me" or "/v1/trips/where" or "/staff/trips/open", l[1] + " said yes to " + body); }
        }
        foreach (var after in new[] { "x", "-1", "", "99999999999999999999" }) Say.Is(Refusals.BadRequest, await C.Get<NewsAnswer>("/v1/news?after=" + after, city.Auth));
        foreach (var form in new Dictionary<string, string>[] { [], new() { ["grant_type"] = "password", ["username"] = "a", ["password"] = "b" }, new() { ["grant_type"] = Grants.Ticket }, new() { ["grant_type"] = "client_credentials" } }) Assert.True((await C.Token(form)).Refusal is Refusals.BadRequest or Refusals.TicketBad);
        foreach (var form in new Dictionary<string, string>[] { new() { ["grant_type"] = Grants.Refresh }, new() { ["grant_type"] = Grants.Refresh, ["refresh_token"] = "x" } }) Assert.True((await C.Token(form)).Refusal is Refusals.BadRequest or Refusals.SessionOver);
        Say.Is(Refusals.BadRequest, await C.Get<string>("/nothing")); Say.Is(Refusals.BadRequest, await C.Get<string>("/v1/me")); Say.Yes(await C.Me(p));
    }
    [Fact] public async Task TooOldAndTooMany()
    {
        await using var o = await Own.Make(new() { ["OldestWords"] = "2", ["PerMinute"] = "20", ["TripsPerMinute"] = "20" });
        using var h = new HttpClient(); h.DefaultRequestHeaders.Add(Heads.Words, "1"); Say.Is(Refusals.OtherWords, await new Client(o.Stack, h).Get<string>("/v1/servers")); Say.Yes(await o.C.Get<string>("/v1/servers"));
        var all = new List<Said<ChallengeAnswer>>(); for (var i = 0; i < 25; i++) all.Add(await o.C.Post<ChallengeAnswer>("/v1/challenge", copy: "a"));
        Assert.Equal(20, all.Count(a => a.No == null)); Say.Is(Refusals.SlowDown, all[^1]); Assert.InRange(all[^1].No!.RetryAfter!.Value, 1, 61); Say.Yes(await o.C.Get<string>("/v1/servers"));
        // trips: each community by itself, however it writes its number
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid()); async Task<string> Asks(string id) => (await o.C.Post<WorkAnswer>("/v1/trips/work", new WorkAsk(L1), "Server " + id + ".x", copy: "a")).No!.Refusal;
        for (var i = 0; i < 20; i++) Assert.Equal(Refusals.BadKey, await Asks(i % 2 == 0 ? one.ToString() : one.ToString("N").ToUpperInvariant())); Assert.Equal(Refusals.SlowDown, await Asks(one.ToString("B"))); Assert.Equal(Refusals.BadKey, await Asks(two.ToString()));
    }
}
