using Online.Shell;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Online.Till;

public sealed record FoundEntry(string Lot, Guid Account, string Reason, long Coins);

// Coins he found while playing (TILL-20)
public sealed partial class Books
{
    /// <summary>visit:2026-12-24, and nothing else.</summary>
    static DateOnly? DayOf(string reason) => Regex.IsMatch(reason, @"\A[a-z]{1,20}:[0-9]{4}-[0-9]{2}-[0-9]{2}\z") && DateOnly.TryParseExact(reason[^10..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    static async Task SetFound(Tx t, FoundEntry e, DateTimeOffset made)
    {
        if (DayOf(e.Reason) is not { } day) { await Strange(t, e.Lot, "journal: found on no day"); return; }
        await Hold(t, e.Account); var lot = long.Parse(e.Lot);
        await t.Do("insert into till.lot (id, account, bought, found, size, free, made) values (@lot, @Account, false, true, @Coins, @Coins, @made)", new { lot, e.Account, e.Coins, made });
        await t.Do("insert into till.found (account, day, reason, coins, lot) values (@Account, @day, @Reason, @Coins, @lot)", new { e.Account, day, e.Reason, e.Coins, lot });
    }
}
