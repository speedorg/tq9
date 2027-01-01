using System.Buffers.Text;
using System.Text.Json;
using Npgsql;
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

    /// <summary>The city asks as it always does, until the old statement counts no more.</summary>
    static Task Hears(City city, string old, string me, int seconds = 60) => Later.Until(async () => { await city.Listen(); return Counts(city, old, me) == null; }, seconds);

    /// <summary>OUT-8: money back at the bank, nobody of ours does anything, and within a minute the city takes the old statement no more.</summary>
    [Fact] public async Task WithinAMinute()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await city.Listen();
        var order = await Wears(o, c, kim); var old = await Looks(c, kim, city); Assert.Single(Counts(city, old, me)!.May);
        _ = (await c.As<OrderAnswer>(kim, "/v1/purse/give-back", new GiveBackAsk(order, [.. (await o.T.Purse(Guid.Parse(kim.Account))).Things.Select(x => x.Id)]))).Ok; Assert.Equal("back", (await o.T.Purse(Guid.Parse(kim.Account))).Orders.Single().State);
        await Hears(city, old, me); Assert.Empty(Counts(city, await Looks(c, kim, city), me)!.May);
        city.Restart(); Assert.Null(Counts(city, old, me));
    }

    static Task<long> Changes(OwnTill o) => o.Stack.Ask<long>("select count(*) from till.change");
    static Task Taken(OwnTill o, long many = 1) => Later.Until(async () => await Changes(o) >= many, 40);
    /// <summary>Holds one row, as an act that is not over yet.</summary>
    static async Task<NpgsqlConnection> Hold(Stack s, string row)
    {
        var c = new NpgsqlConnection(await s.AdminLine()); await c.OpenAsync(Stop); await using var q = new NpgsqlCommand("begin; select 1 from " + row + " for update", c); await q.ExecuteNonQueryAsync(Stop); return c;
    }
    static async Task Let(NpgsqlConnection held) { await using (var q = new NpgsqlCommand("commit", held)) await q.ExecuteNonQueryAsync(Stop); await held.DisposeAsync(); }
    static async Task<Order[]> Told(City city, string? who = null) => [.. (await city.Read("0")).Orders.Where(x => x.Kind == NewsKinds.LooksChanged && (who == null || x.Who == who))];

    /// <summary>OUT-4: the door dies while it writes the news. The mark and the news are one act.</summary>
    [Fact] public async Task KilledBetweenReadAndWrite()
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await city.Listen(); var order = await Wears(o, c, kim); var old = await Looks(c, kim, city);
        var held = await Hold(s, $"communities.community where id = '{city.Id}'"); await o.T.Bank(order); await Taken(o);
        await Later.Until(async () => await s.Ask<long>("select count(*) from pg_stat_activity where wait_event_type = 'Lock' and query like '%communities.community%'") > 0, 40);
        s.Kill("a"); s.Kill("b"); await Let(held); foreach (var copy in new[] { "a", "b" }) Assert.StartsWith("READY", await s.Start(copy)); await Hears(city, old, me); Assert.Single(await Told(city, me));
    }

    /// <summary>OUT-5: the news says who and from which number on, and nothing else. Two cities that lay theirs side by side find neither the same number nor the same moment.</summary>
    [Fact] public async Task TellsNothingElse()
    {
        Assert.Equal(["Deletion", "Kind", "N", "On", "Taken", "Text", "Until", "What", "Who"], typeof(Order).GetProperties().Select(x => x.Name).Where(x => x != "EqualityContract").Order(StringComparer.Ordinal));
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var order = await Wears(o, c, kim); var numbers = new List<(long Stated, long Told)>(); var cities = new List<(City City, string Me)>();
        for (var i = 0; i < 2; i++) { var city = await c.NewCity(kim); await city.Listen(); cities.Add((city, await Joins(c, kim, city))); }
        var stated = new List<long>(); foreach (var (city, me) in cities) stated.Add(Counts(city, await Looks(c, kim, city), me)!.Taken); await o.T.Bank(order); var told = new List<long>();
        foreach (var (city, me) in cities)
        {
            await Later.Until(async () => (await Told(city)).Length > 0, 60); var x = Assert.Single(await Told(city)); Assert.Equal((me, null, null, null, null), (x.Who, x.Until, x.Deletion, x.What, x.Text)); Assert.Equal(0, x.On % 86_400); told.Add(x.Taken!.Value);
        }
        Assert.True(Math.Abs(stated[0] - stated[1]) > 60_000, "stated " + string.Join(" ", stated)); Assert.True(Math.Abs(told[0] - told[1]) > 60_000, "told " + string.Join(" ", told)); Assert.Equal(told[0] - stated[0], told[1] - stated[1]);
    }

    /// <summary>OUT-6: the news is late and he already has a new statement. The old one dies with the news, the new one lives.</summary>
    [Fact] public async Task LateNewsAndNewStatement()
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await city.Listen(); var order = await Wears(o, c, kim); var old = await Looks(c, kim, city);
        var held = await Hold(s, "communities.told"); await o.T.Bank(order); await Taken(o); var fresh = await Looks(c, kim, city); await Task.Delay(3000, Stop); await city.Listen(); Assert.NotNull(Counts(city, old, me)); Assert.Empty(Counts(city, fresh, me)!.May);
        await Let(held); await Hears(city, old, me); Assert.NotNull(Counts(city, fresh, me));
    }

    /// <summary>OUT-7: cities that get to know him in the very moment something is taken back: whatever statement got out with the hat dies in each of them.</summary>
    [Fact] public async Task CityLearnsHimMeanwhile()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var lee = await c.Enter("lee"); var cities = new List<City>(); for (var i = 0; i < 6; i++) { var city = await c.NewCity(i < 3 ? kim : lee, "City " + i); await city.Listen(); cities.Add(city); }
        var order = await Wears(o, c, kim); var got = new List<(City City, string Me, string Text)>(); for (var i = 0; i < 2; i++) got.Add((cities[i], await Joins(c, kim, cities[i]), await Looks(c, kim, cities[i])));
        var back = o.T.GiveBack(Guid.Parse(kim.Account), order); await Task.WhenAll(cities.Skip(2).Select(async (city, i) => { await Task.Delay(i * 40, Stop); var me = await Joins(c, kim, city); var text = await Looks(c, kim, city); lock (got) got.Add((city, me, text)); })); _ = (await back).Ok;
        await Taken(o); foreach (var (city, me, text) in got.Where(x => May(x.Text) != "[]")) await Hears(city, text, me);
        foreach (var (city, me, _) in got) { await city.Listen(); Assert.Empty(Counts(city, await Looks(c, kim, city), me)!.May); }
    }

    /// <summary>OUT-7: he is deleted before his news is written. There is none for him, and whoever comes after him is heard.</summary>
    [Fact] public async Task DeletedMeanwhile()
    {
        await using var o = await OwnTill.Make(new() { ["DeletionDays"] = "7" }); var (s, c) = (o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var lee = await c.Enter("lee"); var city = await c.NewCity(lee); var (me, his) = (await Joins(c, kim, city), await Joins(c, lee, city)); await city.Listen();
        var orders = new[] { await Wears(o, c, kim), await Wears(o, c, lee) }; var held = await Hold(s, "communities.told"); await o.T.Bank(orders[0]); await Taken(o); _ = (await c.Delete(kim)).Ok; await city.Listen(); await c.MoveClock(TimeSpan.FromDays(7.1));
        await Later.Until(async () => (await city.Read("0")).Orders.Any(x => x.Kind == NewsKinds.Gone && x.Who == me), 40); await Let(held); await o.T.Bank(orders[1]); await Later.Until(async () => (await Told(city, his)).Length == 1, 60); Assert.Empty(await Told(city, me));
    }

    /// <summary>OUT-8: what no door has fetched for ten minutes stands before the staff.</summary>
    [Fact] public async Task OldestIsShown()
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack)); var order = await Wears(o, c, await o.Enter()); s.Kill("a"); s.Kill("b"); await o.T.Bank(order); await Taken(o); Assert.Null((await o.T.State()).Unheard);
        await o.T.MoveClock(TimeSpan.FromMinutes(11)); Assert.NotNull((await o.T.State()).Unheard); foreach (var copy in new[] { "a", "b" }) Assert.StartsWith("READY", await s.Start(copy)); await Later.Until(async () => (await o.T.State()).Unheard == null, 40);
    }
}
