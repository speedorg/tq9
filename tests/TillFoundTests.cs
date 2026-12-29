using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-20: coins that nobody paid for.</summary>
public sealed class TillFound
{
    internal static string Visit(int daysAgo) => $"visit:{DateTime.UtcNow.AddDays(-daysAgo):yyyy-MM-dd}";
    [Fact] public async Task OneDayOnce()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var lee = Guid.NewGuid(); var day = Visit(0); t.Stack.KillAll(); await t.Stack.Backup(); foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        var lot = Assert.Single((await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => t.Found(kim, day)))).Select(a => a.Ok.Order).Distinct()); Assert.Equal(10, (await t.Purse(kim)).Coins);
        Say.Is(Refusals.BadRequest, await t.Found(kim, day, 11)); Say.Yes(await t.Found(lee, day)); Assert.NotEqual(lot, (await t.Found(lee, day)).Ok.Order);
        t.Stack.KillAll(); await t.Stack.Restore(); foreach (var till in new[] { false, true }) { var (code, said) = await t.Stack.Open(till: till); Assert.True(code == 0, said); } foreach (var l in await t.Stack.StartAll()) Assert.StartsWith("READY", l);
        Assert.Equal(lot, (await t.Found(kim, day)).Ok.Order); Assert.Equal(10, (await t.Purse(kim)).Coins); Say.Is(Refusals.LimitReached, await t.Found(kim, day.Replace("visit", "party"))); await TillShared.Sound(t);
    }
    /// <summary>The till counts for itself: whoever has the key of the door gets one lot a day and 300 coins a month out of it, and no days that are long gone or not yet there.</summary>
    [Fact] public async Task LimitHolds()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); var end = DateTime.UtcNow.Day;              // the last days of the month before
        foreach (var i in new[] { 0, 1 }) Say.Yes(await t.Found(kim, Visit(end + i), 140)); Say.Is(Refusals.LimitReached, await t.Found(kim, Visit(end + 2), 21)); Say.Is(Refusals.LimitReached, await t.Found(kim, Visit(end).Replace("visit", "party"), 1));
        Say.Yes(await t.Found(kim, Visit(end + 2), 20)); Say.Yes(await t.Found(kim, Visit(0), 300)); Assert.Equal(600, (await t.Purse(kim)).Coins);
        var lee = Guid.NewGuid(); foreach (var bad in new[] { Visit(-2), Visit(40), "visit", "visit:2026-02-30", "Visit:" + Visit(0)[6..], "", Visit(0) + "x" }) Say.Is(Refusals.BadRequest, await t.Found(lee, bad)); foreach (var bad in new[] { 0, -1 }) Say.Is(Refusals.BadRequest, await t.Found(lee, Visit(0), bad));
        foreach (var much in new[] { 301, long.MaxValue }) Say.Is(Refusals.LimitReached, await t.Found(lee, Visit(0), much)); Say.Yes(await t.Gift(lee, 49_995)); Say.Is(Refusals.PurseFull, await t.Found(lee, Visit(0))); await TillShared.Sound(t);
    }
}
