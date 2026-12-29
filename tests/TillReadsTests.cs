using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;
using Online.Till;

namespace Online.Tests;

/// <summary>SHELL-19: what the next program writes into the journal, this one reads already.</summary>
public sealed class TillReads(TillShared s) : IClassFixture<TillShared>
{
    Shopping T => s.T;
    async Task Again(string kind, object body)
    {
        await using var db = NpgsqlDataSource.Create(await T.Stack.AdminLine()); var set = new TillSettings();
        await new Work(db, TimeProvider.System, new Chance(), set).In(async t =>
        {
            await Books.Again(t, new Entry(1, Guid.NewGuid(), t.Now, kind, JsonSerializer.SerializeToElement(body, JournalFile.Form))); return 0;
        }, stop: TestContext.Current.CancellationToken);
    }
    /// <summary>The next program may lock him while this one still serves him: he buys nothing here either, and nothing open is charged.</summary>
    [Fact] public async Task LockIsObeyed()
    {
        var kim = Guid.NewGuid(); var id = await T.Bought(kim); var open = (await T.Buy(kim)).Ok.Order; await T.Agree(open);
        await Again("lock", new LockEntry(id, "bank")); Say.Is(Refusals.BuyingLocked, await T.Buy(kim)); Say.Is(Refusals.BuyingLocked, await T.Finish(kim, open));
        Assert.Equal("begun", (await T.Sales()).Single(x => x.Order == open).State); Say.Yes(await T.Spend(kim)); Say.Yes(await T.Buy(Guid.NewGuid()));
        await Again("unlock", new UnlockEntry(id, ["bank"], "tester")); Assert.Equal("paid", (await T.Finish(kim, open)).Ok.State);
    }
    /// <summary>An order given up, and one that was charged when its room was gone: frozen, and the wish to give it back goes to the shop from here too.</summary>
    [Fact] public async Task GivenUpAndTooLate()
    {
        var kim = Guid.NewGuid(); var id = (await T.Buy(kim)).Ok.Order; Task<PurseOrder> Row() => T.Purse(kim).ContinueWith(p => p.Result.Orders.Single());
        await Again("failed", new FailedEntry(id)); Assert.Equal("failed", (await Row()).State);
        await Again("paid", new PaidEntry(id, true)); await Again("failed", new FailedEntry(id)); Assert.Equal(("paid", "wish"), ((await Row()).State, (await Row()).Hold));
        await T.Lie((await T.Sales()).Single(x => x.Order == id) with { State = "charged" }); await TillShared.Until(async () => (await Row()).State == "back", "it goes back by itself", 90);
        Assert.Equal((0, 0), ((await T.Purse(kim)).Coins, (await T.Purse(kim)).Frozen)); Assert.Equal(1, (await T.Sales()).Single(x => x.Order == id).Paybacks); await TillShared.Sound(T);
    }
    /// <summary>An order by the price table: what the next program wrote about it stays as it was, and this one brings it to its end.</summary>
    [Fact] public async Task OrderWithAPrice()
    {
        var kim = Guid.NewGuid(); const string Id = "4294967000", Late = "4294967002"; var at = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        Task<string?> Row(string id) => T.Stack.Ask<string>($"select concat_ws(' ', coins, cents, country, currency, price_no, tax, extract(epoch from charged_at)::bigint, state) from till.orders where id = {id}");
        foreach (var id in new[] { Id, Late }) await Again("asked", new AskedEntry(id, kim, Guid.NewGuid(), "", 138, 20_700, "JP", "JPY", 1)); Assert.Equal("138 20700 JP JPY 1 asked", await Row(Id));
        await Again("paid", new PaidEntry(Id, Tax: 1881, Charged: at)); Assert.Equal($"138 20700 JP JPY 1 1881 {at.ToUnixTimeSeconds()} paid", await Row(Id)); Assert.Equal(138, (await T.Purse(kim)).Coins);
        await Again("back", new BackEntry(Id, "shop", "support", 5, at.AddDays(1))); Assert.Equal($"138 20700 JP JPY 1 1881 {at.ToUnixTimeSeconds()} back", await Row(Id));
        await Again("back", new BackEntry(Late, "shop", "support", 1881, at)); Assert.Equal($"138 20700 JP JPY 1 1881 {at.ToUnixTimeSeconds()} back", await Row(Late)); await TillShared.Sound(T);
    }
    /// <summary>The next program may shut a country while this one still serves it: nothing new is sold there and nothing open is charged, by price or from a pack.</summary>
    [Fact] public async Task ShutIsObeyed()
    {
        var (kim, ann) = (Guid.NewGuid(), Guid.NewGuid()); await T.Buyer(kim, "FR"); await T.Buyer(ann, "US", "USD"); var open = (await T.Order(kim)).Ok.Order; await T.Agree(open); ShutEntry Shut(bool shut) => new("country", "FR", shut, "tester", "the law there");
        await Again("shut", Shut(true)); Say.Is(Refusals.ClosedHere, await T.Order(kim)); Say.Is(Refusals.ClosedHere, await T.Buy(kim)); Say.Is(Refusals.ClosedHere, await T.Finish(kim, open)); Assert.Equal("begun", (await T.Sales()).Single(x => x.Order == open).State);
        var w = (await T.Send<WaresAnswer>("/v1/purse/wares", null, kim)).Ok; Assert.Equal((null, Refusals.ClosedHere), (w.Price, w.NoPrice)); await T.Ordered(ann, currency: "USD");
        await Again("shut", Shut(false)); Assert.Equal("paid", (await T.Finish(kim, open)).Ok.State); await TillShared.Sound(T);
    }
    /// <summary>Coins of a day that the next program gave him: they are his here too, and go first.</summary>
    [Fact] public async Task FoundIsHis()
    {
        var kim = Guid.NewGuid(); await T.Bought(kim); await Again("found", new FoundEntry("4294967297", kim, "visit:2026-12-24", 10)); Assert.Equal(510, (await T.Purse(kim)).Coins);
        Assert.Equal(new(10, 0, 290), (await T.Spend(kim)).Ok.From);
        await Again("found", new FoundEntry("4294967298", kim, "visit", 10)); Assert.Equal(210, (await T.Purse(kim)).Coins); Assert.Contains((await T.State()).Strange, x => x.Said.Contains("on no day")); await TillShared.Sound(T);
    }
    /// <summary>What the next program put into his list and what he has seen of it.</summary>
    [Fact] public async Task SeenIsGone()
    {
        var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); foreach (var who in new[] { kim, lee }) { await T.Purse(who); await T.Stack.Sql($"insert into till.purse (account) values ('{who}') on conflict do nothing; insert into till.waits (account, why, lot, coins, ended, at) select '{who}', 'gift', n::text, 5, '{{}}', now() from generate_series(1, 2) n"); }
        await Again("seen", new SeenEntry(kim, ["gift:1", "gift:9"])); Assert.Equal("2", await T.Stack.Ask<string>($"select string_agg(lot, ' ' order by lot) from till.waits where account = '{kim}'")); Assert.Equal(2, await T.Stack.Ask<long>($"select count(*) from till.waits where account = '{lee}'"));
    }
    /// <summary>What the next program lets several people pay together: held until all have paid, back when it ends, and over for all when the money of one goes back.</summary>
    [Fact] public async Task SharesAreHis()
    {
        var (kim, lee, place) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()); var gift = (await T.Gift(kim, 200)).Ok.Order; var order = await T.Bought(lee);
        async Task<(Guid Id, Guid Share)> Opens() { var e = new CommonEntry(Guid.NewGuid(), kim, Guid.NewGuid(), "hat", 300, place, [new(kim, 150), new(lee, 150)], Guid.NewGuid(), [new(gift, 150)]); await Again("common", e); return (e.Id, e.Share); }
        async Task Has(Guid who, long coins, long held, int things) { var p = await T.Purse(who); Assert.Equal((coins, held, things), (p.Coins, p.Held, p.Things.Length)); }
        Task Joins(Guid id) => Again("joined", new JoinedEntry(Guid.NewGuid(), id, lee, Guid.NewGuid(), [new(order, 150)]));
        var first = await Opens(); await Has(kim, 50, 150, 0); Say.Is(Refusals.NotEnough, await T.Spend(kim)); await Again("left", new LeftEntry(first.Share, kim)); await Has(kim, 200, 0, 0); await Joins(first.Id); await Has(lee, 350, 150, 0);
        await Again("void", new VoidEntry(first.Id, "time")); await Has(lee, 500, 0, 0); var told = (await T.Purse(lee)).Waits!.Single(); Assert.Equal(("share", 150L), (told.Why, told.Coins)); Say.Yes(await T.Seen(lee, told.No)); Assert.Empty((await T.Purse(lee)).Waits!);
        var second = await Opens(); await Joins(second.Id); await Has(kim, 50, 0, 1); await Has(lee, 350, 0, 1); await Again("left", new LeftEntry(second.Share, kim)); await Has(kim, 50, 0, 1); await TillShared.Sound(T);
        await T.Bank(order, why: "support"); await TillShared.Until(async () => (await T.Purse(lee)).Orders.Single().State == "back", "it went back"); await Has(lee, 0, 0, 0); await Has(kim, 200, 0, 0);
        Assert.Equal(["hat"], (await T.Purse(kim)).Waits!.Single(w => w.Why == "share").Ended); Assert.Equal(2, (await T.Out()).Count(r => r.Account == kim.ToString() || r.Account == lee.ToString())); await TillShared.Sound(T);
    }
    [Fact] public async Task LocksAndWhy()
    {
        var id = await T.Bought(Guid.NewGuid());
        Task<string?> Open() => T.Stack.Ask<string>($"select coalesce(string_agg(why, ' ' order by why), '') from till.locked where order_id = {id} and not judged");
        foreach (var why in new[] { "bank", "fraud", "fraud" }) await Again("lock", new LockEntry(id, why)); Assert.Equal("bank fraud", await Open());
        await Again("unlock", new UnlockEntry(id, ["fraud"], "tester")); await Again("lock", new LockEntry(id, "fraud")); Assert.Equal("bank", await Open());
        await Again("lock", new LockEntry("4711", "bank")); Assert.Contains((await T.State()).Strange, x => x.Order == "4711");
        await Again("hold", new HoldEntry(id, "staff", "part-refund", 100, null, Ends: ["x"], Said: "sun")); Assert.Equal("sun", await T.Stack.Ask<string>($"select back_why from till.orders where id = {id}"));
        await Again("back", new BackEntry(id, "shop", "moon")); Assert.Equal("back moon", await T.Stack.Ask<string>($"select state || ' ' || back_why from till.orders where id = {id}"));
    }
}
