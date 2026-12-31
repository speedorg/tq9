using System.Text.Json;
using Online.Contract;
using Online.Kit;
using Online.Till;

namespace Online.Tests;

/// <summary>TILL-17: every word of the shop leads to one act, and why money went back is kept.</summary>
public sealed class TillWords
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static async Task<string> State(Shopping t, Guid who, string order) => (await t.Purse(who)).Orders.Single(x => x.Order == order).State;
    static Task Gone(Shopping t, Guid who, string order) => TillShared.Until(async () => await State(t, who, order) == "back", "it is booked");
    static Task<Said<Yes>> Unlock(Shopping t, string order, params string[] why) => Unlock(t, Guid.NewGuid(), order, why);
    static Task<Said<Yes>> Unlock(Shopping t, Guid request, string order, params string[] why) => t.Send<Yes>("/staff/till/unlock", new UnlockAsk(request.ToString(), order, why, "tester"));

    /// <summary>He asked, support, bank, fraud, no reason, a reason nobody knows: the money is gone each time, the reason stands with staff, and only the first two leave him buying.</summary>
    [Fact] public async Task EachWordOneAct()
    {
        await using var o = await OwnTill.Make(); var t = o.T;
        foreach (var (word, kept, locks) in new[] { ("asked", "asked", false), ("support", "support", false), ("bank", "bank", true), ("fraud", "fraud", true), (null, "not said", true), ("moon", "moon", true), ("fraud\0\ud83d\ude00x", "fraud???x", true) })
        {
            var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Bank(id, why: word); await Gone(t, kim, id);
            var row = (await t.State()).Backs!.Single(b => b.Order == id); Assert.Equal((kept, locks, kim.ToString()), (row.Why, row.Locks, row.Account));
            var again = await t.Buy(kim); if (locks) Say.Is(Refusals.BuyingLocked, again); else Say.Yes(again);
        }
        // he gave it back here: his own wish is no reason to lock
        var lee = Guid.NewGuid(); var own = await t.Bought(lee); Assert.Equal("back", (await t.GiveBack(lee, own)).Ok.State); Assert.Equal(("asked", false), (await t.State()).Backs!.Where(b => b.Order == own).Select(b => (b.Why, b.Locks)).Single()); Say.Yes(await t.Buy(lee));
        // failed ends the order, and charged later all the same counts, once
        var max = Guid.NewGuid(); var late = (await t.Buy(max)).Ok.Order; await t.Refuse(late); Assert.Equal("failed", (await t.Finish(max, late)).Ok.State);
        await t.Lie((await t.Sales()).Single(s => s.Order == late) with { State = "charged" }); await TillShared.Until(async () => await State(t, max, late) == "paid", "it counts"); Assert.Equal(500, (await t.Purse(max)).Coins); await TillShared.Sound(t);
    }

    /// <summary>The bank took one order back. He buys nothing and nothing open is charged, but what else he has stays his. A person who saw it opens it; the same word again locks nothing, a new one does; a restore forgets neither.</summary>
    [Fact] public async Task AfterFraudAPersonLooks()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var one = await t.Bought(kim); await t.Bought(kim); var open = (await t.Buy(kim)).Ok.Order; await t.Agree(open);
        await t.Bank(one, why: "fraud"); await Gone(t, kim, one); Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); Say.Is(Refusals.BuyingLocked, await t.Finish(kim, open)); Assert.Equal("begun", (await t.Sales()).Single(s => s.Order == open).State);
        Assert.Equal(500, (await t.Purse(kim)).Coins); Say.Yes(await t.Spend(kim)); Say.Yes(await t.Buy(Guid.NewGuid()));
        t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); Say.Is(Refusals.AmountChanged, await Unlock(t, one)); Say.Is(Refusals.AmountChanged, await Unlock(t, one, "bank")); var seen = Guid.NewGuid(); foreach (var _ in new[] { 1, 2 }) Say.Yes(await Unlock(t, seen, one, "fraud")); Assert.Equal("paid", (await t.Finish(kim, open)).Ok.State);
        // the shop says the same word once more, with the moment of now
        var told = DateTimeOffset.UtcNow; await t.Lie((await t.Sales()).Single(s => s.Order == one) with { Paybacks = 0 }); await TillShared.Until(() => t.Stack.Ask<bool>($"select report_to >= '{told:O}' from till.sales"), "it is read"); Say.Yes(await t.Buy(kim));
        await t.Lie((await t.Sales()).Single(s => s.Order == one) with { Why = "bank" }); await TillShared.Until(async () => (await t.State()).Backs!.Any(b => b.Order == one && b.Why == "bank" && b.Locks), "a new word"); Say.Is(Refusals.BadRequest, await Unlock(t, seen, one, "bank")); Say.Is(Refusals.BuyingLocked, await t.Buy(kim));
        t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); }
        Assert.Equal(1, await t.Stack.Ask<long>($"select count(*) from till.locked where order_id = {one} and why = 'bank' and not judged"));        // from the journal alone: a moment later the shop says it again
        foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); Say.Yes(await Unlock(t, one, "bank")); Say.Yes(await t.Buy(kim)); await TillShared.Sound(t);
    }

    /// <summary>A part of the money went back for fraud: that locks as the whole does, and the rest stays frozen for a person besides.</summary>
    [Fact] public async Task PartLocksToo()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var open = (await t.Buy(kim)).Ok.Order; await t.Agree(open); await t.Bank(id, 100, "fraud"); await TillShared.Until(async () => (await t.Purse(kim)).Frozen == 500, "frozen");
        Assert.Equal(("fraud", true), (await t.State()).Backs!.Where(b => b.Order == id).Select(b => (b.Why, b.Locks)).Single()); Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); Say.Is(Refusals.BuyingLocked, await t.Finish(kim, open));
        Say.Yes(await Unlock(t, id, "fraud")); Say.Yes(await t.Buy(kim)); Assert.Equal(500, (await t.Purse(kim)).Frozen); await TillShared.Sound(t);
    }

    /// <summary>The sums are in doubt, the word fraud is not: he buys nothing until a person has looked.</summary>
    [Theory, InlineData("back", 520, "fraud"), InlineData("chargeback", 0, "fraud"), InlineData("back", 520, null)] public async Task OddSumLocksToo(string state, long back, string? word)
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var was = (await t.Sales()).Single();
        await t.Lie(was with { State = state, BackCents = back, Why = word }); var kept = word ?? "not said"; await TillShared.Until(async () => (await t.State()).Backs!.Any(b => b.Order == id && b.Why == kept && b.Locks), "it locks");
        Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); Assert.Equal(500, (await t.Purse(kim)).Frozen); Assert.Contains((await t.State()).Strange, x => x.Order == id && x.Said.EndsWith("Why: " + kept)); Say.Yes(await Unlock(t, id, kept)); Say.Yes(await t.Buy(kim)); await TillShared.Sound(t);
    }
    /// <summary>The money is booked all the same, and the reason is one we do not know.</summary>
    [Fact] public async Task ReasonThatIsNoText()
    {
        foreach (var why in new[] { "4", "{\"code\":[1]}", "\"\\ud83d\"" })
        {
            var r = JsonSerializer.Deserialize<ShopOrder>("{\"order\":\"7\",\"state\":\"back\",\"cents\":1,\"backCents\":1,\"at\":\"2026-01-01T00:00:00Z\",\"why\":" + why + "}", JsonSerializerOptions.Web)!;
            Assert.Equal(("7", "unreadable"), (r.Order, r.Why));
        }
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var id = await t.Bought(kim); var was = (await t.Sales()).Single();
        await t.Lie(was with { State = "back", BackCents = was.Cents, Pack = "coded" }); await Gone(t, kim, id); Assert.Equal(("unreadable", true), (await t.State()).Backs!.Select(b => (b.Why, b.Locks)).Single());
    }
    /// <summary>Staff see why beside a lot that waits for them, also when the reason locks nothing.</summary>
    [Fact] public async Task HeldLotsSayWhy()
    {
        await using var o = await OwnTill.Make(new() { ["MostBacks"] = "1" }); var t = o.T; var (part, one, two) = (await t.Bought(Guid.NewGuid()), await t.Bought(Guid.NewGuid()), await t.Bought(Guid.NewGuid()));
        async Task Held(string id, string how) { await TillShared.Until(async () => (await t.State()).Held.Any(h => h.Order == id), "it is held"); Assert.Equal((how, "support"), (await t.State()).Held.Where(h => h.Order == id).Select(h => (h.Why, h.Said)).Single()); }
        await t.Bank(part, 100, "support"); await Held(part, "part-refund");
        await t.Bank(one, why: "support"); await TillShared.Until(async () => (await t.State()).Backs!.Length == 1, "the hour is full"); await t.Bank(two, why: "support"); await Held(two, "many-backs"); await TillShared.Sound(t);
    }
    /// <summary>TILL-10 holds the booking up. The lock does not wait for it, and stands also when the money is booked later.</summary>
    [Fact] public async Task FloodDoesNotHoldTheLock()
    {
        await using var o = await OwnTill.Make(new() { ["MostBacks"] = "1" }); var t = o.T; await t.Bank(await t.Bought(Guid.NewGuid()), why: "support"); await TillShared.Until(async () => (await t.State()).Backs!.Length == 1, "the hour is full");
        var kim = Guid.NewGuid(); var id = await t.Bought(kim); await t.Bank(id); await TillShared.Until(async () => (await t.State()).Held.Any(h => h.Order == id && h.Why == "many-backs"), "it waits"); Say.Is(Refusals.BuyingLocked, await t.Buy(kim));
        Say.Yes(await t.Send<Yes>("/staff/till/let", new LetAsk(Guid.NewGuid().ToString(), "tester"))); await Gone(t, kim, id); Say.Is(Refusals.BuyingLocked, await t.Buy(kim)); Say.Yes(await Unlock(t, id, "bank")); Say.Yes(await t.Buy(kim)); await TillShared.Sound(t);
    }
}
