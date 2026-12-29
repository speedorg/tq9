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
