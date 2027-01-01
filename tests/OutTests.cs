using Online.Kit;

namespace Online.Tests;

/// <summary>What the till takes back stands in a list for the cities (OUT).</summary>
public sealed class Out
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static async Task<string> Wears(Shopping t, Guid who) { var order = await t.Bought(who); _ = (await t.Spend(who)).Ok; return order; }
    static Task<long> Changes(OwnTill o) => o.Stack.Ask<long>("select count(*) from till.change");
    static Task Back(Shopping t, Guid who) => TillShared.Until(async () => (await t.Purse(who)).Orders.Single().State == "back", "paid back");
    static async Task Starts(OwnTill o) { foreach (var l in await o.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(o.T); }
    static async Task Older(OwnTill o, bool lost)
    {
        var s = o.Stack; s.KillAll(); await s.Restore(); if (lost) File.Delete(s.TillFile.Path);
        var (code, said) = await s.Open(); Assert.True(code == 0, said); (code, said) = await s.Open(journalIsLost: lost, till: true); Assert.True(code == 0, said);
    }

    /// <summary>OUT-1: when the change cannot be written, nothing is paid back in our books either; and a payback that takes nothing from him makes none.</summary>
    [Fact] public async Task SameActOrNone()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var order = await Wears(t, kim);
        await o.Stack.Sql("create function till.no() returns trigger language plpgsql as $$ begin raise exception 'no'; end $$; create trigger no before insert on till.change for each row execute function till.no()");
        await t.Bank(order); await Task.Delay(8000, Stop); var p = await t.Purse(kim); Assert.NotEqual("back", p.Orders.Single().State); Assert.Single(p.Things);
        await o.Stack.Sql("drop trigger no on till.change"); await Back(t, kim); Assert.Empty((await t.Purse(kim)).Things); Assert.Equal(kim.ToString(), Assert.Single(await t.Out()).Account);
        var lee = Guid.NewGuid(); await t.Bank(await t.Bought(lee)); await Back(t, lee); Assert.Equal(1, await Changes(o));
    }
    /// <summary>OUT-2: what could still be lost with the machine is told to nobody.</summary>
    [Fact] public async Task WaitsForTheJournal()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var order = await Wears(t, kim); var f = new FileInfo(o.Stack.TillFile.Path) { IsReadOnly = true };
        try { await t.Bank(order); await TillShared.Until(async () => await Changes(o) == 1, "booked"); for (var i = 0; i < 6; i++) { await Task.Delay(500, Stop); Assert.Empty(await t.Out()); } } finally { f.IsReadOnly = false; }
        await TillShared.Until(async () => (await t.Out()).Length == 1, "told");
    }
    /// <summary>OUT-3: two paybacks at once; the first one takes its time, in two steps, as no step may last over five seconds. The other is not seen before it.</summary>
    [Fact] public async Task TwoAtOnce()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var (kim, lee) = (Guid.NewGuid(), Guid.NewGuid()); var (his, hers) = (await Wears(t, kim), await Wears(t, lee));
        await o.Stack.Sql($"create function till.slow() returns trigger language plpgsql as $$ begin if new.account = '{kim}' then perform pg_sleep(4); end if; return new; end $$; create trigger slow before insert on till.change for each row execute function till.slow(); create constraint trigger slower after insert on till.change deferrable initially deferred for each row execute function till.slow()");
        var first = t.GiveBack(kim, his); await Task.Delay(1500, Stop); var second = t.GiveBack(lee, hers); var seen = new List<string>(); var after = 0L;
        await TillShared.Until(async () => { foreach (var r in await t.Out(after)) { seen.Add(r.Account); after = r.N; } return seen.Count == 2; }, "both told"); _ = await first; _ = await second; Assert.Equal([kim.ToString(), lee.ToString()], seen);
    }
    /// <summary>A program from before this list opened the copy: it raised the life and nothing here.</summary>
    [Fact] public async Task OpenedByAnOlderOne()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); o.Stack.KillAll(); await o.Stack.Backup(); await Starts(o); Say.Yes(await t.Gift(kim, 5)); await Older(o, false); await Starts(o); await t.Bank(await Wears(t, kim), why: "support"); await TillShared.Until(async () => (await t.Out()).Length == 1, "told"); var first = (await t.Out())[0]; var order = await Wears(t, kim);
        await o.Stack.Sql("update till.out set first = 0, last = 0; delete from till.change"); await t.Bank(order, why: "support"); await TillShared.Until(async () => (await t.Out()).Length == 1, "told again"); var now = (await t.Out())[0];
        Assert.True(now.N >= first.N && now.Looks >= first.Looks, now + " after " + first);
    }
    /// <summary>OUT-3: the books are an older copy, then even without the journal. The numbers go on above every one that was given, and what is booked again is told again.</summary>
    [Fact] public async Task AfterARestore()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var order = await Wears(t, kim); o.Stack.KillAll(); await o.Stack.Backup(); await Starts(o);
        await t.Bank(order, why: "support"); await TillShared.Until(async () => (await t.Out()).Length == 1, "told"); var last = (await t.Out())[0];
        foreach (var lost in new[] { false, true })
        {
            await Older(o, lost); await Starts(o); await TillShared.Until(async () => (await t.Out(last.N)).Length == 1, "told again above " + last.N); var now = (await t.Out(last.N))[0]; Assert.True(now.Looks > last.Looks, now + " after " + last); last = now;
        }
    }
    /// <summary>OUT-3: the hat was bought after the backup and the journal is gone too, so our books know no hat when the money goes back. The city hears it all the same, also when the copy knew only the order and not yet that it was paid. What is bought and paid back after that makes no news without a thing.</summary>
    /// <remarks>And once more from the same copy, with the journal that began after the loss: the payback now comes out of the journal and is told all the same.</remarks>
    [Theory, InlineData(true), InlineData(false)] public async Task HatNobodyRemembers(bool paid)
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var order = paid ? await t.Bought(kim) : (await t.Buy(kim)).Ok.Order; o.Stack.KillAll(); await o.Stack.Backup(); await Starts(o);
        if (!paid) { await t.Agree(order); Assert.Equal("paid", (await t.Finish(kim, order)).Ok.State); } _ = (await t.Spend(kim)).Ok; await Older(o, true); await Starts(o);
        Assert.Empty((await t.Purse(kim)).Things); await t.Bank(order, why: "support"); await TillShared.Until(async () => (await t.Out()).Length == 1, "told");
        var lee = Guid.NewGuid(); await t.Bank(await t.Bought(lee), why: "support"); await Back(t, lee); Assert.Equal(1, await Changes(o));
        await Older(o, false); Assert.Equal(1, await o.Stack.Ask<long>($"select count(*) from till.change where account = '{kim}'"));
    }
}
