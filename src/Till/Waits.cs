using Online.Contract;
using Online.Shell;
using System.Text.RegularExpressions;

namespace Online.Till;

public sealed record SeenEntry(Guid Account, string[] Nos);

// What waits until he has seen it (TILL-21)
public sealed partial class Books
{
    public const int WaitsAtOnce = 100;
    /// <summary>Part of the act that brought it, so no line of its own: the same act puts it here again after a restore.</summary>
    static Task Waits(Tx t, Guid account, string why, string lot, long coins, string[] ended, DateTimeOffset at) =>
        t.Do("insert into till.waits (account, why, lot, coins, ended, at) values (@account, @why, @lot, @coins, @ended, @at)", new { account, why, lot, coins, ended, at });
    /// <summary>He has seen these. What is in his list no more was seen before: yes once more, and no second line.</summary>
    public static async Task<Yes> Seen(Tx t, Guid account, string[]? nos)
    {
        if (nos is not { Length: > 0 and <= WaitsAtOnce } || nos.Any(n => n == null || !Regex.IsMatch(n, @"\A((gift|found|back):[1-9][0-9]{0,18}|share:[0-9a-f-]{36})\z"))) throw new Refuse(Refusals.BadRequest);
        await Hold(t, account); var there = await t.Many<string>("select why || ':' || lot from till.waits where account = @account and why || ':' || lot = any(@nos) order by n", new { account, nos });
        if (there.Count > 0) { var e = new SeenEntry(account, [.. there]); await t.Journal("seen", e); await SetSeen(t, e); }
        return new();
    }
    static async Task<(WaitRow[] Rows, long More)> Waiting(Tx t, Guid account)
    {
        var rows = await t.Many<WaitLine>("select why, lot, coins, ended, at from till.waits where account = @account order by n limit @WaitsAtOnce", new { account, WaitsAtOnce });
        var more = rows.Count < WaitsAtOnce ? 0 : await t.One<long>("select count(*) from till.waits where account = @account", new { account }) - rows.Count;
        return ([.. rows.Select(w => new WaitRow($"{w.Why}:{w.Lot}", w.Why, w.Coins, w.Ended, w.At))], more);
    }
    sealed class WaitLine { public string Why { get; init; } = ""; public string Lot { get; init; } = ""; public long Coins { get; init; } public string[] Ended { get; init; } = []; public DateTimeOffset At { get; init; } }
    static async Task SetSeen(Tx t, SeenEntry e) { await Hold(t, e.Account); await t.Do("delete from till.waits where account = @Account and why || ':' || lot = any(@Nos)", e); }
}
