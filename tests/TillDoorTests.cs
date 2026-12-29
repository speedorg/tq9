using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>From the player through the door to the till and back (TILL-13, 14, DEL-6).</summary>
public sealed class TillDoor(TillShared s) : IClassFixture<TillShared>
{
    readonly Client C = new(s.Stack); readonly Shopping T = s.T;
    static string Name() => "7656" + Guid.NewGuid().ToString("N")[..12];
    static Task<Said<OrderAnswer>> Buy(Client c, Person p) => c.As<OrderAnswer>(p, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499));

    [Fact] public async Task BuysAsHimself()
    {
        var (kim, lee) = (await C.Enter(Name()), await C.Enter(Name())); var o = (await Buy(C, kim)).Ok.Order; await T.Agree(o); Assert.Equal("paid", (await C.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(o))).Ok.State);
        Assert.Equal(kim.Login, (await T.Sales()).Single(x => x.Order == o).Buyer); Assert.Equal(500, (await C.As<PurseAnswer>(kim, "/v1/purse")).Ok.Coins); Assert.Equal(500, (await T.Purse(Guid.Parse(kim.Account))).Coins);
        Say.Is(Refusals.NoSuchOrder, await C.As<OrderAnswer>(lee, "/v1/purse/finish", new OrderAsk(o))); Say.Is(Refusals.NoSuchOrder, await C.As<OrderAnswer>(lee, "/v1/purse/give-back", new OrderAsk(o))); Assert.Equal(0, (await C.As<PurseAnswer>(lee, "/v1/purse")).Ok.Coins);
        // what he claims to be does not count
        using var h = new HttpClient(); using var q = new HttpRequestMessage(HttpMethod.Post, s.Stack.Address("a") + "/v1/purse") { Content = new StringContent("{}", null, "application/json") }; q.Headers.TryAddWithoutValidation("Authorization", Client.Bearer(lee)); q.Headers.Add(Heads.Account, kim.Account);
        Assert.DoesNotContain("500", await (await h.SendAsync(q, TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Say.Yes(await C.Ban(kim.Account)); Say.Is(Refusals.Banned, await C.As<PurseAnswer>(kim, "/v1/purse"));
    }
    static async Task Rich(Client c, Shopping t, Person p, params string[] things)
    {
        var o = (await c.As<OrderAnswer>(p, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "middle", 999))).Ok.Order; await t.Agree(o); _ = (await c.As<OrderAnswer>(p, "/v1/purse/finish", new OrderAsk(o))).Ok;
        foreach (var x in things) _ = (await c.As<SpendAnswer>(p, "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), x, 5000))).Ok;
    }
    static Task<Said<LooksAnswer>> Looks(Client c, Person p, City city) => c.As<LooksAnswer>(p, "/v1/looks", new LooksAsk(city.Id));
    /// <summary>LOOKS: what he wears, for one city, without a word about money.</summary>
    [Fact] public async Task WhatHeMayWear()
    {
        var (kim, lee) = (await C.Enter(Name()), await C.Enter(Name())); var a = await C.NewCity(lee); var b = await C.NewCity(await C.Enter(Name())); Say.Is(Refusals.NotYours, await Looks(C, kim, a)); Say.Is(Refusals.BadRequest, await C.As<LooksAnswer>(kim, "/v1/looks", new LooksAsk("x")));
        var me = (await C.Pass(kim, a.Id)).Ok.Person; var other = (await C.Pass(kim, b.Id)).Ok.Person; await a.Listen(); await b.Listen(); var none = (await Looks(C, kim, a)).Ok; Assert.Empty(a.Gate.Looks(none.Text, me, null, out _)!.May);
        await Rich(C, T, kim, "hat", "pin", "pin"); var x = (await Looks(C, kim, a)).Ok; var y = (await Looks(C, kim, b)).Ok; var body = a.Gate.Looks(x.Text, me, none.Text, out var why)!; Assert.Equal("", why);
        Assert.Equal(["hat", "pin"], body.May.Select(r => r.What).OrderBy(w => w)); Assert.InRange(x.Until - s.Stack.Now, TimeSpan.FromDays(28.9), TimeSpan.FromDays(30.1));
        // the same row has the same name here each time, and another one in another city; and nothing else is in it
        Assert.Equal(body.May, a.Gate.Looks((await Looks(C, kim, a)).Ok.Text, me, null, out _)!.May); Assert.Empty(body.May.Select(r => r.Id).Intersect(b.Gate.Looks(y.Text, other, null, out _)!.May.Select(r => r.Id)));
        var plain = System.Text.Encoding.UTF8.GetString(Paper.Bytes(x.Text.Split('.')[1])!); Assert.DoesNotContain(kim.Account, plain); var whole = System.Text.Json.Nodes.JsonNode.Parse(plain)!; Assert.Equal(["aud", "exp", "iat", "iss", "may", "num", "taken", "who"], whole.AsObject().Select(f => f.Key).Order(StringComparer.Ordinal)); foreach (var row in whole["may"]!.AsArray()) Assert.Equal(["id", "what"], row!.AsObject().Select(f => f.Key).Order(StringComparer.Ordinal)); foreach (var t in (await C.As<PurseAnswer>(kim, "/v1/purse")).Ok.Things) Assert.DoesNotContain(t.Id, plain);
        // for him, for this city, and an older one does not take the place of a newer one
        Assert.Null(a.Gate.Looks(x.Text, "somebody", null, out why)); Assert.Equal(Refusals.PassNotHolder, why); Assert.Null(b.Gate.Looks(x.Text, other, null, out why)); Assert.Equal(Refusals.OtherCity, why); Assert.Null(a.Gate.Looks(none.Text, me, x.Text, out why)); Assert.Equal(Refusals.NotNewer, why); Assert.NotNull(a.Gate.Looks(x.Text, me, x.Text, out _));
        // no moment that two cities could compare
        var (one, two) = (a.Gate.Looks(x.Text, me, null, out _)!, b.Gate.Looks(y.Text, other, null, out _)!); Assert.Equal(0, one.At % 86400); Assert.Equal(0, one.Until % 86400); Assert.True(Math.Abs(one.Number - two.Number) > 60_000);
        Assert.Null(a.Gate.Looks((await C.Pass(kim, a.Id)).Ok.Pass, me, null, out _)); Assert.NotNull(a.Gate.Looks(x.Text, me, "torn", out _)); Say.Yes(await C.Ban(kim.Account)); Say.Is(Refusals.Banned, await Looks(C, kim, a));
    }
    /// <summary>Nobody knows how long it is.</summary>
    sealed class Slow(byte[] b) : MemoryStream(b) { public override bool CanSeek => false; }
    [Fact] public async Task CoinsDoNotVanishUnasked()
    {
        var kim = await C.Enter(Name()); var o = (await Buy(C, kim)).Ok.Order; await T.Agree(o); _ = (await C.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(o))).Ok;
        Say.Is(Refusals.HasCoins, await C.Delete(kim)); Say.Yes(await C.Me(kim)); Say.Yes(await C.Delete(kim, true)); Say.Yes(await C.Delete(kim));
        var lee = await C.Enter(Name()); Say.Yes(await C.Delete(lee));
        // an order nobody has heard of yet may be paid all the same; and the yes also counts when it comes without a length
        var ann = await C.Enter(Name()); _ = (await Buy(C, ann)).Ok; Say.Is(Refusals.HasCoins, await C.Delete(ann));
        using var h = new HttpClient(); using var q = new HttpRequestMessage(HttpMethod.Post, s.Stack.Address("a") + "/v1/me/delete") { Content = new StreamContent(new Slow("{\"request\":\"7a1f0c52-3c5e-4d0b-9a63-0f6f3f1f5a11\",\"evenCoins\":true}"u8.ToArray())) { Headers = { ContentType = new("application/json") } } }; q.Headers.TryAddWithoutValidation("Authorization", Client.Bearer(ann)); Assert.True((await h.SendAsync(q, TestContext.Current.CancellationToken)).IsSuccessStatusCode); Say.Is(Refusals.SessionOver, await C.Me(ann));
        var odd = await C.Enter(Name()); var word = (await Buy(C, odd)).Ok.Order; await T.Lie((await T.Sales()).Single(x => x.Order == word) with { State = "unknown" });
        Assert.Equal("failed", (await C.As<OrderAnswer>(odd, "/v1/purse/finish", new OrderAsk(word))).Ok.State); Say.Is(Refusals.HasCoins, await C.Delete(odd));
        // an order that is on its way while the till is asked: nobody is deleted then, whatever he says
        var eve = await C.Enter(Name()); await s.Stack.Sql($"insert into door.buying (id, account, began) values (gen_random_uuid(), '{eve.Account}', clock_timestamp())");
        Say.Is(Refusals.TryAgain, await new Client(s.Stack) { Patience = 0 }.Delete(eve, true)); Say.Yes(await C.Me(eve));
        // a name that no header can carry as it is
        var bob = await C.Enter("Zoë-" + Guid.NewGuid().ToString("N")[..10]); var o2 = (await Buy(C, bob)).Ok.Order; Assert.Equal(bob.Login, (await T.Sales()).Single(x => x.Order == o2).Buyer);
    }
}
public sealed class TillDoorAlone
{
    /// <summary>LOOKS-2, 3: taken back it is in no newer statement; and a stolen key gives nobody a coat.</summary>
    [Fact] public async Task TakenBack()
    {
        await using var o = await OwnTill.Make(); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = (await c.Pass(kim, city.Id)).Ok.Person; await city.Listen(); async Task<LooksAnswer> Looks() => (await c.As<LooksAnswer>(kim, "/v1/looks", new LooksAsk(city.Id))).Ok;
        var order = (await c.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))).Ok.Order; await t.Agree(order); _ = (await c.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(order))).Ok; _ = (await c.As<SpendAnswer>(kim, "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), "hat", 300))).Ok;
        var had = await Looks(); Assert.Single(city.Gate.Looks(had.Text, me, null, out _)!.May); await s.Sql("update till.spending set ended = now()"); var now = await Looks(); Assert.Empty(city.Gate.Looks(now.Text, me, had.Text, out _)!.May); Assert.Null(city.Gate.Looks(had.Text, me, now.Text, out _));
        // the thief wrote one with a number far ahead; its key is withdrawn, and a true one counts again
        var body = System.Text.Json.Nodes.JsonNode.Parse(Paper.Bytes(had.Text.Split('.')[1])!)!.AsObject(); body["num"] = long.MaxValue; s.NewKey(Kinds.Looks, "l2"); var stolen = s.SignWith("statement-l2.pem", Kinds.Looks, "l2", System.Text.Encoding.UTF8.GetBytes(body.ToJsonString()));
        async Task Heard() => await Later.Until(async () => { await city.Listen(); return city.Gate.Memory().Keys.Text == s.KeysNow; }, 20); await Heard(); Assert.NotNull(city.Gate.Looks(stolen, me, now.Text, out _)); Assert.Null(city.Gate.Looks(now.Text, me, stolen, out _));
        s.WithdrawKey("l2"); await Heard(); Assert.Null(city.Gate.Looks(stolen, me, null, out var why)); Assert.Equal(Refusals.WrongKey, why); Assert.NotNull(city.Gate.Looks(now.Text, me, stolen, out _));
    }
    /// <summary>TILL-14: the copy is older than his account. He paid, so he comes back under the same number and finds his coins.</summary>
    [Fact] public async Task PayingKeepsTheNumber()
    {
        await using var o = await OwnTill.Make(); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack)); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var kim = await c.Enter("76561"); var lee = await c.Enter("76562"); var order = (await c.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))).Ok.Order; await t.Agree(order); Assert.Equal("paid", (await c.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(order))).Ok.State);
        s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        var again = await c.Enter("76561"); Assert.Equal(kim.Account, again.Account); Assert.Equal(500, (await c.As<PurseAnswer>(again, "/v1/purse")).Ok.Coins); Assert.NotEqual(lee.Account, (await c.Enter("76562")).Account);
        // after one more restore the card he still holds deletes nothing: he logs in first, and is asked about his coins
        s.KillAll(); await s.Restore(); (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        Say.Is(Refusals.SessionOver, await c.Delete(again, true)); Say.Yes(await c.Ban(kim.Account)); Say.Is(Refusals.Banned, await c.TryEnter(new Person("76561"))); Say.Yes(await c.Unban(kim.Account)); var back = await c.Enter("76561"); Assert.Equal(kim.Account, back.Account); Say.Is(Refusals.HasCoins, await c.Delete(back)); Say.Yes(await c.Delete(back, true)); Assert.NotEqual(kim.Account, (await c.Enter("76561")).Account);
    }
    static async Task DoorsAgain(Stack s, bool named) { if (named) s.More.Remove("Till"); else s.More["Till"] = ""; foreach (var x in Stack.Copies) { s.Kill(x); Assert.StartsWith("READY", await s.Start(x)); } }
    /// <summary>DEL-6: a door that was not told where its till is does not say that he has nothing, whether he paid or was given coins.</summary>
    [Theory, InlineData(true), InlineData(false)] public async Task TillNotNamed(bool paid)
    {
        await using var o = await OwnTill.Make(); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack) { Patience = 0 }); var kim = await o.Enter();
        if (paid) await Pays(c, t, kim);
        else Say.Yes(await t.Gift(Guid.Parse(kim.Account), 50));
        await DoorsAgain(s, named: false); foreach (var x in Stack.Copies) foreach (var even in new[] { false, true }) Say.Is(Refusals.TryAgain, await c.As<DeleteAnswer>(kim, "/v1/me/delete", new DeleteAsk(Guid.NewGuid().ToString(), even), x));
        Say.Yes(await c.Me(kim)); await DoorsAgain(s, named: true); Say.Is(Refusals.HasCoins, await c.Delete(kim)); Say.Yes(await c.Delete(kim, true));
    }
    static async Task Pays(Client c, Shopping t, Person p)
    {
        var o = (await c.As<OrderAnswer>(p, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))).Ok.Order; await t.Agree(o); Assert.Equal("paid", (await c.As<OrderAnswer>(p, "/v1/purse/finish", new OrderAsk(o))).Ok.State);
    }
    /// <summary>A place without a till: whoever tries to buy there changes nothing for anybody.</summary>
    [Fact] public async Task NeverATill()
    {
        await using var o = await Own.Make(); var (kim, lee) = (await o.C.Enter("kim"), await o.C.Enter("lee")); Say.Is(Refusals.SalesShut, await o.C.As<OrderAnswer>(lee, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))); Say.Yes(await o.C.Delete(kim));
    }
    /// <summary>The same when the copy that was put back is older than the till.</summary>
    [Fact] public async Task TillNotNamedAfterARestore()
    {
        var s = await Own.New(start: false, till: true); await using var o = new OwnTill { Stack = s, T = new(s) }; await s.Backup(); await s.StartAgain(); await TillShared.Ready(o.T); var c = new Client(s) { Patience = 0 }; var kim = await o.Enter();
        await Pays(c, o.T, kim);
        s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(till: true); Assert.True(code == 0, said);
        await DoorsAgain(s, named: false); var again = await o.Enter(); Assert.Equal(kim.Account, again.Account); Say.Is(Refusals.TryAgain, await c.Delete(again)); s.More.Remove("Till"); await s.StartAgain(); Assert.Equal(500, (await c.As<PurseAnswer>(again, "/v1/purse")).Ok.Coins); Say.Is(Refusals.HasCoins, await c.Delete(again));
    }
    /// <summary>One copy of the till away: nobody notices. Both away: the purse asks for patience, the rest of the door goes on, nobody is deleted unasked.</summary>
    [Fact] public async Task TillAway()
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 0 }); var kim = await o.Enter(); s.Kill("till-a"); for (var i = 0; i < 6; i++) Say.Yes(await c.As<PurseAnswer>(kim, "/v1/purse"));
        s.Kill("till-b"); Say.Is(Refusals.TryAgain, await c.As<PurseAnswer>(kim, "/v1/purse")); Say.Is(Refusals.TryAgain, await c.Delete(kim)); Say.Yes(await c.Me(kim)); Assert.Equal("open", await s.StateOf());
        // "we do not know" is never "he has nothing"
        var city = await c.NewCity(kim); Say.Yes(await c.Pass(kim, city.Id)); Say.Is(Refusals.TryAgain, await c.As<LooksAnswer>(kim, "/v1/looks", new LooksAsk(city.Id)));
    }
    /// <summary>TILL-20: no coins of any origin before the door has the line that keeps his number.</summary>
    [Fact] public async Task GiftKeepsTheNumber()
    {
        await using var o = await OwnTill.Make(); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack)); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var kim = await c.Enter("76561"); var gift = new GiftAsk(Guid.NewGuid().ToString(), kim.Account, 400, "tester", "sorry"); Say.Is(Refusals.NoSuchAccount, await t.Send<OrderAnswer>("/staff/till/gift", gift));
        Task<Said<Yes>> Known(string who) => c.Post<Yes>("/staff/known", new StaffAsk(who, "tester"), "Staff " + s.StaffKey); Say.Is(Refusals.NoSuchAccount, await Known(Guid.NewGuid().ToString())); Say.Yes(await Known(kim.Account)); Say.Yes(await t.Send<OrderAnswer>("/staff/till/gift", gift));
        s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        var again = await c.Enter("76561"); Assert.Equal(kim.Account, again.Account); Assert.Equal(400, (await c.As<PurseAnswer>(again, "/v1/purse")).Ok.Coins); Say.Yes(await t.Send<OrderAnswer>("/staff/till/gift", gift)); Assert.Equal(400, (await c.As<PurseAnswer>(again, "/v1/purse")).Ok.Coins);
    }
    /// <summary>TILL-20: a day with a pass brings coins once, however many passes; a till that is away then hears of it later; whoever is gone leaves no days behind.</summary>
    [Fact] public async Task VisitsAreFound()
    {
        await using var o = await OwnTill.Make(new() { ["VisitCoins"] = "10" }); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var city = await c.NewCity(kim); var other = await c.NewCity(kim); foreach (var till in Stack.Tills) s.Kill(till);
        foreach (var x in new[] { city, other, city }) Say.Yes(await c.Pass(kim, x.Id)); await Task.Delay(1500); foreach (var till in Stack.Tills) Assert.StartsWith("READY", await s.Start(till));
        await TillShared.Until(async () => (await t.Purse(Guid.Parse(kim.Account))).Coins == 10, "the visit counted"); Say.Yes(await c.Pass(kim, city.Id)); await Task.Delay(6000); Assert.Equal(10, (await t.Purse(Guid.Parse(kim.Account))).Coins);
        Assert.Equal(1, await s.Ask<long>("select count(*) from door.visit")); Assert.Equal(1, await s.Ask<long>("select count(*) from door.buyer")); foreach (var x in new[] { city, other }) Say.Yes(await c.As<Yes>(kim, "/v1/communities/close", new CommunityAsk(x.Id))); Say.Yes(await c.Delete(kim, true)); Assert.Equal(0, await s.Ask<long>("select count(*) from door.visit"));
    }
    /// <summary>DEL-6: coins of a day are on their way while he deletes himself: he is not told that he has none. Whoever has said that they may go does not wait.</summary>
    [Fact] public async Task DeletedWhileCoinsAreOnTheirWay()
    {
        await using var o = await OwnTill.Make(new() { ["VisitCoins"] = "10" }); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack) { Patience = 0 }); var kim = await o.Enter(); var lee = await new Client(o.Stack).Enter("lee"); var ann = await new Client(o.Stack).Enter("ann");
        foreach (var p in new[] { kim, lee }) foreach (var told in new[] { true, false })       // told after the till was asked, and not told yet
        {
            await s.Sql($"delete from door.visit where account = '{p.Account}'"); await s.Sql($"insert into door.visit (account, day, coins, told, ask_at) values ('{p.Account}', (now() at time zone 'utc')::date, 10, {told}, now() + interval '1 hour')"); Say.Is(Refusals.TryAgain, await c.Delete(p));
        }
        await s.Sql($"update door.visit set told = false where account = '{kim.Account}'");
        // a day the till would not take any more holds up nobody
        var max = await new Client(o.Stack).Enter("max"); await s.Sql($"insert into door.visit (account, day, coins, ask_at) values ('{max.Account}', (now() at time zone 'utc')::date - 40, 10, now() - interval '1 hour')"); Say.Yes(await c.Delete(max));
        Say.Yes(await c.Delete(lee, true)); await s.Sql("update door.visit set ask_at = now()"); await TillShared.Until(async () => (await t.Purse(Guid.Parse(kim.Account))).Coins == 10, "the day counted"); Say.Is(Refusals.HasCoins, await c.Delete(kim)); Say.Yes(await c.Delete(kim, true));
        // a door whose clock is slow says by the clock of the database when the till was told
        await c.MoveClock(TimeSpan.FromMinutes(-10)); await s.Sql($"insert into door.visit (account, day, coins, told, ask_at) values ('{ann.Account}', (now() at time zone 'utc')::date, 10, false, now() - interval '1 hour')"); await TillShared.Until(() => s.Ask<bool>($"select told from door.visit where account = '{ann.Account}'"), "the till was told"); Assert.True(await s.Ask<bool>($"select ask_at > now() - interval '5 minutes' from door.visit where account = '{ann.Account}'"));
    }
}
