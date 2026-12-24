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
    /// <summary>Nobody knows how long it is.</summary>
    sealed class Slow(byte[] b) : MemoryStream(b) { public override bool CanSeek => false; }
    [Fact] public async Task CoinsDoNotVanishUnasked()
    {
        var kim = await C.Enter(Name()); var o = (await Buy(C, kim)).Ok.Order; await T.Agree(o); _ = (await C.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(o))).Ok;
        Say.Is(Refusals.HasCoins, await C.As<Yes>(kim, "/v1/me/delete")); Say.Yes(await C.Me(kim)); Say.Yes(await C.As<Yes>(kim, "/v1/me/delete", new DeleteAsk(true))); Say.Yes(await C.As<Yes>(kim, "/v1/me/delete"));
        var lee = await C.Enter(Name()); Say.Yes(await C.As<Yes>(lee, "/v1/me/delete"));
        // an order nobody has heard of yet may be paid all the same; and the yes also counts when it comes without a length
        var ann = await C.Enter(Name()); _ = (await Buy(C, ann)).Ok; Say.Is(Refusals.HasCoins, await C.As<Yes>(ann, "/v1/me/delete"));
        using var h = new HttpClient(); using var q = new HttpRequestMessage(HttpMethod.Post, s.Stack.Address("a") + "/v1/me/delete") { Content = new StreamContent(new Slow("{\"evenCoins\":true}"u8.ToArray())) }; q.Headers.TryAddWithoutValidation("Authorization", Client.Bearer(ann)); Assert.True((await h.SendAsync(q, TestContext.Current.CancellationToken)).IsSuccessStatusCode); Say.Is(Refusals.SessionOver, await C.Me(ann));
        // an order that is on its way while the till is asked: nobody is deleted then, whatever he says
        var eve = await C.Enter(Name()); await s.Stack.Sql($"insert into door.buying (id, account, began) values (gen_random_uuid(), '{eve.Account}', clock_timestamp())");
        Say.Is(Refusals.TryAgain, await new Client(s.Stack) { Patience = 0 }.As<Yes>(eve, "/v1/me/delete", new DeleteAsk(true))); Say.Yes(await C.Me(eve));
        // a name that no header can carry as it is
        var bob = await C.Enter("Zoë-" + Guid.NewGuid().ToString("N")[..10]); var o2 = (await Buy(C, bob)).Ok.Order; Assert.Equal(bob.Login, (await T.Sales()).Single(x => x.Order == o2).Buyer);
    }
}
public sealed class TillDoorAlone
{
    /// <summary>TILL-14: the copy is older than his account. He paid, so he comes back under the same number and finds his coins.</summary>
    [Fact] public async Task PayingKeepsTheNumber()
    {
        await using var o = await OwnTill.Make(); var (t, s, c) = (o.T, o.Stack, new Client(o.Stack)); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var kim = await c.Enter("76561"); var lee = await c.Enter("76562"); var order = (await c.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))).Ok.Order; await t.Agree(order); Assert.Equal("paid", (await c.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(order))).Ok.State);
        s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        var again = await c.Enter("76561"); Assert.Equal(kim.Account, again.Account); Assert.Equal(500, (await c.As<PurseAnswer>(again, "/v1/purse")).Ok.Coins); Assert.NotEqual(lee.Account, (await c.Enter("76562")).Account);
        // after one more restore the card he still holds deletes nothing: he logs in first, and is asked about his coins
        s.KillAll(); await s.Restore(); (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        Say.Is(Refusals.SessionOver, await c.As<Yes>(again, "/v1/me/delete", new DeleteAsk(true))); Say.Yes(await c.Ban(kim.Account)); Say.Is(Refusals.Banned, await c.TryEnter(new Person("76561"))); Say.Yes(await c.Unban(kim.Account)); var back = await c.Enter("76561"); Assert.Equal(kim.Account, back.Account); Say.Is(Refusals.HasCoins, await c.As<Yes>(back, "/v1/me/delete")); Say.Yes(await c.As<Yes>(back, "/v1/me/delete", new DeleteAsk(true))); Assert.NotEqual(kim.Account, (await c.Enter("76561")).Account);
    }
    /// <summary>One copy of the till away: nobody notices. Both away: the purse asks for patience, the rest of the door goes on, nobody is deleted unasked.</summary>
    [Fact] public async Task TillAway()
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 0 }); var kim = await o.Enter(); s.Kill("till-a"); for (var i = 0; i < 6; i++) Say.Yes(await c.As<PurseAnswer>(kim, "/v1/purse"));
        s.Kill("till-b"); Say.Is(Refusals.TryAgain, await c.As<PurseAnswer>(kim, "/v1/purse")); Say.Is(Refusals.TryAgain, await c.As<Yes>(kim, "/v1/me/delete")); Say.Yes(await c.Me(kim)); Assert.Equal("open", await s.StateOf());
    }
}
