using System.Buffers.Text;
using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>What the till takes back, every city hears (OUT).</summary>
public sealed class Out
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    /// <summary>A player with something on, in a city that listens.</summary>
    static async Task<string> Wears(OwnTill o, Client c, Person p) { var order = await Buys(o, c, p); await PutsOn(c, p); return order; }
    static async Task PutsOn(Client c, Person p) => _ = (await c.As<SpendAnswer>(p, "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), "hat", 5000))).Ok;
    static async Task<string> Buys(OwnTill o, Client c, Person p)
    {
        var order = (await c.As<OrderAnswer>(p, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), 500, "EUR", 500))).Ok.Order; await o.T.Agree(order);
        _ = (await c.As<OrderAnswer>(p, "/v1/purse/finish", new OrderAsk(order))).Ok; return order;
    }
    static async Task<string> Looks(Client c, Person p, City city) => (await c.As<LooksAnswer>(p, "/v1/looks", new LooksAsk(city.Id))).Ok.Text;
    static async Task<string> Joins(Client c, Person p, City city) => (await c.Pass(p, city.Id)).Ok.Person;
    static LooksBody? Counts(City city, string text, string me) => city.Gate.Looks(text, me, null, out _);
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

    /// <summary>OUT-1: when the change cannot be written, nothing is paid back in our books either; and a payback that takes nothing from him makes none.</summary>
    [Fact] public async Task SameActOrNone()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var id = Guid.Parse(kim.Account); var order = await Wears(o, c, kim);
        await o.Stack.Sql("create function till.no() returns trigger language plpgsql as $$ begin raise exception 'no'; end $$; create trigger no before insert on till.change for each row execute function till.no()");
        await o.T.Bank(order); await Task.Delay(8000, Stop); var p = await o.T.Purse(id); Assert.NotEqual("back", p.Orders.Single().State); Assert.Single(p.Things);
        await o.Stack.Sql("drop trigger no on till.change"); await TillShared.Until(async () => (await o.T.Purse(id)).Orders.Single().State == "back", "paid back after all"); Assert.Empty((await o.T.Purse(id)).Things); Assert.Equal(1, await Changes(o));
        var lee = Guid.NewGuid(); await o.T.Bank(await o.T.Bought(lee)); await TillShared.Until(async () => (await o.T.Purse(lee)).Orders.Single().State == "back", "back without things"); Assert.Equal(1, await Changes(o));
    }

    /// <summary>OUT-2: what could still be lost with the machine is told to no city.</summary>
    [Fact] public async Task WaitsForTheJournal()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await city.Listen(); var order = await Wears(o, c, kim); var old = await Looks(c, kim, city);
        var f = new FileInfo(o.Stack.TillFile.Path) { IsReadOnly = true };
        try { await o.T.Bank(order); await Taken(o); for (var i = 0; i < 12; i++) { await Task.Delay(1000, Stop); await city.Listen(); Assert.NotNull(Counts(city, old, me)); } } finally { f.IsReadOnly = false; }
        await Hears(city, old, me);
    }

    /// <summary>OUT-3: two paybacks at once; the first one takes its time, eight seconds in two steps, as no step may last over five. The other must not be read before it, or the first is never heard of.</summary>
    [Fact] public async Task TwoAtOnce()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var lee = await c.Enter("lee"); var city = await c.NewCity(kim); await city.Listen();
        var all = new List<(Person P, string Me, string Order, string Old)>(); foreach (var p in new[] { kim, lee }) { var me = await Joins(c, p, city); var order = await Wears(o, c, p); all.Add((p, me, order, await Looks(c, p, city))); }
        await o.Stack.Sql($"create function till.slow() returns trigger language plpgsql as $$ begin if new.account = '{kim.Account}' then perform pg_sleep(4); end if; return new; end $$; create trigger slow before insert on till.change for each row execute function till.slow(); create constraint trigger slower after insert on till.change deferrable initially deferred for each row execute function till.slow()");
        var first = new Shopping(o.Stack).GiveBack(Guid.Parse(kim.Account), all[0].Order); await Task.Delay(1500, Stop); var second = new Shopping(o.Stack).GiveBack(Guid.Parse(lee.Account), all[1].Order); _ = await first; _ = await second;
        await Taken(o, 2); foreach (var x in all) await Hears(city, x.Old, x.Me);
    }

    /// <summary>OUT-3: the books are an older copy, then even without the journal. The numbers go on above every one that was given, what is booked again is told again, and what he buys afterwards counts.</summary>
    [Fact] public async Task AfterARestore()
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await city.Listen(); var order = await Wears(o, c, kim); var old = await Looks(c, kim, city);
        s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(o.T);
        await o.T.Bank(order, why: "support"); await Hears(city, old, me); var last = await s.Ask<long>("select max(n) from till.change");
        foreach (var lost in new[] { false, true })
        {
            s.KillAll(); await s.Restore(); if (lost) File.Delete(s.TillFile.Path);
            var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(journalIsLost: lost, till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(o.T); kim = await o.Enter();        // the old copy knows no session any more
            await Later.Until(async () => await s.Ask<long>("select coalesce(max(n), 0) from till.change") is var n && n != 0, 60); var now = await s.Ask<long>("select min(n) from till.change"); Assert.True(now > last, now + " after " + last); last = await s.Ask<long>("select max(n) from till.change");
            await Later.Until(async () => (await Told(city, me)).Length > 0, 60); await city.Listen(); Assert.Null(Counts(city, old, me)); Assert.NotNull(Counts(city, await Looks(c, kim, city), me));
        }
        await o.T.Bought(Guid.Parse(kim.Account)); _ = (await o.T.Spend(Guid.Parse(kim.Account), "hat")).Ok; await city.Listen(); Assert.Single(Counts(city, await Looks(c, kim, city), me)!.May);
    }

    /// <summary>OUT-3: the hat was bought after the backup and the journal is gone too, so our books know no hat when the money goes back. The city hears it all the same; what is bought and paid back after that makes no news without a thing.</summary>
    /// <remarks>Also when the copy knew only the order and not yet that it was paid. And once more from the same copy, with the journal that began after the loss: the payback now comes out of the journal and is told all the same.</remarks>
    [Theory, InlineData(true), InlineData(false)] public async Task HatNobodyRemembers(bool paid)
    {
        await using var o = await OwnTill.Make(); var (s, c) = (o.Stack, new Client(o.Stack)); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await city.Listen(); var order = paid ? await Buys(o, c, kim) : (await c.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), 500, "EUR", 500))).Ok.Order;
        s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(o.T);
        if (!paid) { await o.T.Agree(order); Assert.Equal("paid", (await c.As<OrderAnswer>(kim, "/v1/purse/finish", new OrderAsk(order))).Ok.State); }
        await PutsOn(c, kim); await city.Listen(); var old = await Looks(c, kim, city); Assert.Single(Counts(city, old, me)!.May);
        s.KillAll(); await s.Restore(); File.Delete(s.TillFile.Path); var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(journalIsLost: true, till: true); Assert.True(code == 0, said); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(o.T);
        Assert.Empty((await o.T.Purse(Guid.Parse(kim.Account))).Things); await o.T.Bank(order, why: "support"); await Hears(city, old, me);
        var lee = Guid.NewGuid(); await o.T.Bank(await o.T.Bought(lee), why: "support"); await TillShared.Until(async () => (await o.T.Purse(lee)).Orders.Single().State == "back", "back without things"); Assert.Equal(1, await Changes(o));
        s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { (code, said) = await s.Open(till: till); Assert.True(code == 0, said); }
        Assert.Equal(1, await s.Ask<long>($"select count(*) from till.change where account = '{kim.Account}'"));
    }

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

    /// <summary>OUT-6: a city whose program does not know this news gets no statement with bought things. It gets them as soon as it says that it does.</summary>
    [Fact] public async Task CityThatDoesNotKnow()
    {
        await using var o = await OwnTill.Make(); var c = new Client(o.Stack); var kim = await o.Enter(); var city = await c.NewCity(kim); var me = await Joins(c, kim, city); await Wears(o, c, kim);
        Assert.Equal("[]", May(await Looks(c, kim, city))); await city.Listen(); Assert.Single(Counts(city, await Looks(c, kim, city), me)!.May);
        _ = (await c.Get<NewsAnswer>("/v1/news?after=0&ask=x", city.Auth)).Ok; Assert.Equal("[]", May(await Looks(c, kim, city)));
    }
    static string May(string text) => JsonDocument.Parse(Base64Url.DecodeFromChars(text.Split('.')[1])).RootElement.GetProperty("may").GetRawText();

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
