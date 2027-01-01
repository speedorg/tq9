using System.Buffers.Text;
using System.Text.Json;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>What the till takes back, every city hears (OUT).</summary>
public sealed class OutToCities
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    /// <summary>A player with something on, in a city that listens.</summary>
    static async Task<string> Wears(OwnTill o, Client c, Person p) { var order = await Buys(o, c, p); await PutsOn(c, p); return order; }
    static async Task PutsOn(Client c, Person p) => _ = (await c.As<SpendAnswer>(p, "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), "hat", 5000))).Ok;
    static async Task<string> Buys(OwnTill o, Client c, Person p)
    {
        var order = (await c.As<OrderAnswer>(p, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), null, 500, 500, "EUR"))).Ok.Order; await o.T.Agree(order);
        _ = (await c.As<OrderAnswer>(p, "/v1/purse/finish", new OrderAsk(order))).Ok; return order;
    }
    static async Task<string> Looks(Client c, Person p, City city) => (await c.As<LooksAnswer>(p, "/v1/looks", new LooksAsk(city.Id))).Ok.Text;
    static async Task<string> Joins(Client c, Person p, City city) => (await c.Pass(p, city.Id)).Ok.Person;
    static LooksBody? Counts(City city, string text, string me) => city.Gate.Looks(text, me, null, out _);
    /// <summary>The news as the next program writes it: his statements with this number and lower ones count no more.</summary>
    static Task TellsTaken(OwnTill o, City city, string me, long above) => o.Stack.Sql($"with c as (update communities.community set news = news + 1 where id = '{city.Id}' returning id, news) insert into communities.news (community, n, kind, person, at, taken) select id, news, 'looks-changed', '{me}', now(), {above} + 1 from c");
    /// <summary>What the next program will tell the cities, this one can hand on already: with the number, and only the day. A city that hears it takes the old statement no more, and what comes after it is heard too.</summary>
    [Fact] public async Task ReadBeforeItIsWritten()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var bad = await c.Enter("bad"); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); var his = await Joins(c, bad, city); await city.Listen(); await Wears(o, c, kim);
        var old = await Looks(c, kim, city); var stated = Counts(city, old, me)!; Assert.Single(stated.May); await TellsTaken(o, city, me, stated.Taken); Say.Yes(await c.Ban(bad.Account)); await city.Listen(); Assert.Null(Counts(city, old, me)); city.Restart(); Assert.Null(Counts(city, old, me)); Assert.Contains(his, city.Gate.Memory().Banned.Keys);
        var x = Assert.Single((await city.Read("0")).Orders, x => x.Kind == NewsKinds.LooksChanged); Assert.Equal((me, stated.Taken + 1, 0L), (x.Who, x.Taken, x.On % 86_400));
    }

    /// <summary>OUT-6: a city whose program does not know this news gets no statement with bought things. It gets them as soon as it says that it does.</summary>
    [Fact] public async Task CityThatDoesNotKnow()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await Wears(o, c, kim);
        Assert.Equal("[]", May(await Looks(c, kim, city))); await city.Listen(); Assert.Single(Counts(city, await Looks(c, kim, city), me)!.May);
        _ = (await c.Get<NewsAnswer>("/v1/news?after=0&ask=x", city.Auth)).Ok; Assert.Equal("[]", May(await Looks(c, kim, city)));
    }
    static string May(string text) => JsonDocument.Parse(Base64Url.DecodeFromChars(text.Split('.')[1])).RootElement.GetProperty("may").GetRawText();

    /// <summary>OUT-6: the program of the city was older when the news came, and passed it over. After its update it reads everything again, and until then the bans it knows count.</summary>
    [Fact] public async Task UpdatedCityReadsAgain()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var bad = await c.Enter("bad"); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); var his = await Joins(c, bad, city); await city.Listen(); await Wears(o, c, kim); var old = await Looks(c, kim, city);
        Say.Yes(await c.Ban(bad.Account)); await TellsTaken(o, city, me, Counts(city, old, me)!.Taken); await city.Listen(); Assert.Null(Counts(city, old, me)); var m = city.Gate.Memory(); Assert.Contains(his, m.Banned.Keys);
        var gate = new CityGate(m with { Taken = null }, TimeProvider.System, city.Open, o.Stack.Roots); Assert.NotNull(gate.Looks(old, me, null, out _)); Assert.Null(gate.Memory().Taken); Assert.Equal("0", gate.After);
        for (var i = 0; i < 20 && gate.Memory().Taken == null; i++) { Assert.Contains(his, gate.Memory().Banned.Keys); Assert.Null(gate.Take((await c.Get<NewsAnswer>("/v1/news?" + gate.Question(), city.Auth)).Ok)); }
        Assert.Null(gate.Looks(old, me, null, out _)); Assert.Contains(his, gate.Memory().Banned.Keys);
    }
}
