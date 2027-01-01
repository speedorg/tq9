using System.Text.Json;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>SHARE through the door, as the player asks.</summary>
public sealed class ShareDoor(TillShared s) : IClassFixture<TillShared>
{
    readonly Shopping T = s.T;
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static async Task Gifts(Shopping t, long coins, params Guid[] who) { foreach (var w in who) Say.Yes(await t.Gift(w, coins)); }
    static ShareRow Only(PurseAnswer p) => Assert.Single(p.Shares!);

    /// <summary>Through the door: he names people as his city does and hears of them the same way.</summary>
    [Fact] public async Task NamesPeopleAsHisCityDoes()
    {
        var c = new Client(s.Stack); static string Name() => "7656" + Guid.NewGuid().ToString("N")[..12]; var p = new List<Person>(); for (var i = 0; i < 4; i++) p.Add(await c.Enter(Name())); var city = await c.NewCity(p[0]); var other = await c.NewCity(p[0], "Another"); var here = new List<string>(); foreach (var x in p) here.Add((await c.Pass(x, (x == p[3] ? other : city).Id)).Ok.Person); foreach (var x in p) await Gifts(T, 1000, Guid.Parse(x.Account));
        Task<Said<ShareRow>> Open(Person who, string where, params string[] others) => c.As<ShareRow>(who, "/v1/purse/share/open", new ShareOpenAsk(Guid.NewGuid().ToString(), where, "hat", 300, others));
        Say.Is(Refusals.NoSuchAccount, await Open(p[0], city.Id, here[1], here[3])); Say.Is(Refusals.NoSuchAccount, await Open(p[0], city.Id, p[1].Account)); Say.Is(Refusals.NotYours, await Open(p[3], city.Id, here[1])); Say.Is(Refusals.BadRequest, await Open(p[0], "x", here[1])); Say.Is(Refusals.BadRequest, await Open(p[0], city.Id, "x"));
        var a = (await Open(p[0], city.Id, here[1], here[2])).Ok; Assert.Equal(here[..3], a.Who.Select(w => w.Who)); Assert.Equal(city.Id, a.Community); Assert.Equal([true, false, false], a.Who.Select(w => w.Paid)); var his = Only((await c.As<PurseAnswer>(p[1], "/v1/purse")).Ok); Assert.Equal(here[..3], his.Who.Select(w => w.Who)); Assert.True(his.Who[1].You && !his.Mine);
        var ask = Guid.NewGuid().ToString(); var texts = new List<string>(); using var h = new HttpClient(); async Task Send(Person who, string path, object body)
        {
            using var q = new HttpRequestMessage(HttpMethod.Post, s.Stack.Address("a") + path) { Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), null, "application/json") }; q.Headers.TryAddWithoutValidation("Authorization", Client.Bearer(who)); using var r = await h.SendAsync(q, Stop); texts.Add($"{(int)r.StatusCode} " + await r.Content.ReadAsStringAsync(Stop)); Assert.True(r.IsSuccessStatusCode, texts[^1]);
        }
        await Send(p[1], "/v1/purse/share/join", new ShareJoinAsk(ask, a.Id, 100)); await Send(p[1], "/v1/purse", new Yes()); await Send(p[1], "/v1/purse/share/leave", new ShareLeaveAsk(Only((await c.As<PurseAnswer>(p[1], "/v1/purse")).Ok).Share!)); await Send(p[1], "/v1/purse/share/join", new ShareJoinAsk(Guid.NewGuid().ToString(), a.Id, 100)); await Send(p[2], "/v1/purse/share/join", new ShareJoinAsk(Guid.NewGuid().ToString(), a.Id, 100)); await Send(p[2], "/v1/purse", new Yes()); await Send(p[0], "/v1/purse", new Yes());
        Assert.All(texts, x => Assert.All(p, w => Assert.DoesNotContain(w.Account, x, StringComparison.OrdinalIgnoreCase))); Assert.Contains("whole", texts[^1]); Assert.Contains(here[2], texts[^1]); await TillShared.Sound(T);
        // DEL-6: what lies in an open one is his: no silent end
        var last = (await Open(p[0], city.Id, here[1])).Ok; Say.Yes(await c.As<SpendAnswer>(p[0], "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), "hat", 300))); var coins = (await c.As<PurseAnswer>(p[0], "/v1/purse")).Ok.Coins; for (var i = coins; i > 0; i -= i >= 300 ? 300 : 1) Say.Yes(await c.As<SpendAnswer>(p[0], "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), i >= 300 ? "hat" : "pin", 300)));
        Assert.Equal((0, 150), ((await c.As<PurseAnswer>(p[0], "/v1/purse")).Ok.Coins, (await c.As<PurseAnswer>(p[0], "/v1/purse")).Ok.Held)); Say.Is(Refusals.HasCoins, await c.Delete(p[0])); Say.Yes(await c.As<ShareRow>(p[0], "/v1/purse/share/close", new ShareCloseAsk(last.Id)));
    }
}
