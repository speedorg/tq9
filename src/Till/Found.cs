using Online.Contract;
using Online.Shell;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Online.Till;

public sealed record FoundEntry(string Lot, Guid Account, string Reason, long Coins);

// Coins he found while playing (TILL-20)
public sealed partial class Books
{
    /// <summary>The door has written the line that brings him back under this number. Whoever ordered something has it already.</summary>
    public static async Task<Yes> Known(Tx t, Guid account) { await Hold(t, account); await t.Do("update till.purse set kept = true where account = @account and not kept", new { account }); return new(); }
    static Task<bool> Lasts(Tx t, Guid account) => t.One<bool>("select kept or exists (select from till.orders where account = @account) from till.purse where account = @account", new { account });

    /// <summary>Who he is and what for make the number of the line, so one day never counts twice, also after a restore. How much is found at most, the till counts for itself.</summary>
    public async Task<string> Found(Tx t, Guid account, string reason, long coins, long life)
    {
        await Hold(t, account); var request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"found:{account}:{reason}"))[..16]);
        if (await t.Did(request, "found", "account", account))
        {
            var had = JsonSerializer.Deserialize<FoundEntry>((await t.One<string>("select body from till.journal where id = @request", new { request }))!, JournalFile.Form)!;
            return had.Coins == coins ? had.Lot : throw new Refuse(Refusals.BadRequest);
        }
        var today = DateOnly.FromDateTime(t.Now.UtcDateTime);
        if (DayOf(reason) is not { } day || day > today.AddDays(1) || day < today.AddDays(-35) || coins < 1) throw new Refuse(Refusals.BadRequest);
        var first = new DateOnly(day.Year, day.Month, 1);
        if (coins > set.FoundMonth || await t.One<bool>("select exists (select from till.found where account = @account and day = @day)", new { account, day })
            || await t.One<long>("select coalesce(sum(coins), 0)::bigint from till.found where account = @account and day >= @first and day < @next", new { account, first, next = first.AddMonths(1) }) + coins > set.FoundMonth) throw new Refuse(Refusals.LimitReached, 409);
        if (await Has(t, account) + coins > set.MostCoins) throw new Refuse(Refusals.PurseFull);
        var e = new FoundEntry((await FreshLot(t, life)).ToString(), account, reason, coins); await t.Journal("found", e, request); await SetFound(t, e, t.Now); return e.Lot;
    }
    /// <summary>visit:2026-12-24, and nothing else.</summary>
    static DateOnly? DayOf(string reason) => Regex.IsMatch(reason, @"\A[a-z]{1,20}:[0-9]{4}-[0-9]{2}-[0-9]{2}\z") && DateOnly.TryParseExact(reason[^10..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    static async Task SetFound(Tx t, FoundEntry e, DateTimeOffset made)
    {
        if (DayOf(e.Reason) is not { } day) { await Strange(t, e.Lot, "journal: found on no day"); return; }
        await Hold(t, e.Account); var lot = long.Parse(e.Lot);
        await t.Do("insert into till.lot (id, account, bought, found, size, free, made) values (@lot, @Account, false, true, @Coins, @Coins, @made)", new { lot, e.Account, e.Coins, made });
        await t.Do("insert into till.found (account, day, reason, coins, lot) values (@Account, @day, @Reason, @Coins, @lot)", new { e.Account, day, e.Reason, e.Coins, lot });
        await Waits(t, e.Account, "found", e.Lot, e.Coins, [], made);
    }
}
