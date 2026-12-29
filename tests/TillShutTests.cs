using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-24: selling shut for one way or one country. Giving back is never shut by it.</summary>
public sealed class TillShut
{
    static readonly HttpClient Web = new();
    static ShutAsk Ask(string what, string name, bool shut = true) => new(Guid.NewGuid().ToString(), what, name, shut, "tester", "the law there");
    static Task<Said<Yes>> Send(Shopping t, ShutAsk a) => t.Send<Yes>("/staff/till/shut", a);
    /// <summary>Germany is shut while an order there is open: no new one, and the open one is not charged. America buys on. A restore opens nothing.</summary>
    [Fact] public async Task OneCountryOnly()
    {
        await using var o = await OwnTill.Make(); var (t, s) = (o.T, o.Stack); var (kim, ann) = (Guid.NewGuid(), Guid.NewGuid()); await t.Buyer(ann, "US", "USD"); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); await t.Buyer(ann, "US", "USD");
        var open = (await t.Order(kim)).Ok.Order; var pack = (await t.Buy(kim)).Ok.Order; foreach (var x in new[] { open, pack }) await t.Agree(x); var shut = Ask("country", "DE"); Say.Yes(await Send(t, shut)); Say.Yes(await Send(t, shut)); Say.Is(Refusals.BadRequest, await Send(t, shut with { Shut = false })); Say.Is(Refusals.BadRequest, await Send(t, shut with { Name = "US" }));
        // a question that forgets to say open or shut decides nothing
        async Task<int> Raw(string path, string body) { using var q = new HttpRequestMessage(HttpMethod.Post, s.StaffAddress("till-a") + path) { Content = new StringContent(body, null, "application/json") }; q.Headers.TryAddWithoutValidation("Authorization", "Staff " + s.TillKey("staff")); using var r = await Web.SendAsync(q); return (int)r.StatusCode; }
        Assert.Equal(400, await Raw("/staff/till/shut", $$"""{"request":"{{Guid.NewGuid()}}","what":"country","name":"DE","by":"tester","reason":"none"}""")); Assert.Equal(400, await Raw("/staff/till/sales", $$"""{"request":"{{Guid.NewGuid()}}","by":"tester"}"""));
        async Task Shut() { Say.Is(Refusals.ClosedHere, await t.Order(kim)); Say.Is(Refusals.ClosedHere, await t.Buy(kim)); foreach (var x in new[] { open, pack }) { Say.Is(Refusals.ClosedHere, await t.Finish(kim, x)); Assert.Equal("begun", (await t.Sales()).Single(y => y.Order == x).State); } var w = (await t.Send<WaresAnswer>("/v1/purse/wares", null, kim)).Ok; Assert.Equal((null, Refusals.ClosedHere), (w.Price, w.NoPrice)); }
        await Shut(); await t.Ordered(ann, currency: "USD"); Assert.Equal(("country", "DE", "tester", "the law there"), (await t.State()).Shut!.Select(x => (x.What, x.Name, x.By, x.Reason)).Single());
        s.KillAll(); await s.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await s.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t); await Shut();
        Say.Yes(await Send(t, Ask("country", "DE", false))); Assert.Empty((await t.State()).Shut!); foreach (var x in new[] { open, pack }) Assert.Equal("paid", (await t.Finish(kim, x)).Ok.State);
        foreach (var (what, name) in new[] { ("country", "de"), ("country", "Germany"), ("way", "DE"), ("age", "18"), ("way", "hats") }) Say.Is(Refusals.BadRequest, await Send(t, Ask(what, name))); await TillShared.Sound(t);
    }
    /// <summary>The selling of coins is shut everywhere. What he has he may spend and give back, and what was charged before counts.</summary>
    [Fact] public async Task GivingBackStaysOpen()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var one = await t.Ordered(kim); await t.Ordered(kim); var late = (await t.Order(kim)).Ok.Order; await t.Lie((await t.Sales()).Single(x => x.Order == late) with { State = "charged" }); Say.Yes(await Send(t, Ask("way", "coins"))); Say.Yes(await Send(t, Ask("country", "DE")));
        Say.Is(Refusals.ClosedHere, await t.Order(kim)); Assert.Equal("paid", (await t.Finish(kim, late)).Ok.State); Say.Yes(await t.Spend(kim)); Assert.Equal("back", (await t.GiveBack(kim, one)).Ok.State); Assert.Equal(1000, (await t.Purse(kim)).Coins);
        Say.Yes(await Send(t, Ask("country", "DE", false))); Say.Is(Refusals.ClosedHere, await t.Order(kim)); Say.Yes(await Send(t, Ask("way", "coins", false))); Say.Yes(await t.Order(kim)); await TillShared.Sound(t);        // each by itself
    }
}
