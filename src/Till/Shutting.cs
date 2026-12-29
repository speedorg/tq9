using Online.Contract;
using Online.Shell;

namespace Online.Till;

/// <param name="What">way or country</param>
public sealed record ShutEntry(string What, string Name, bool Shut, string By, string Reason);

// What staff shut, each by itself (TILL-24). Spending and giving back ask nothing of this
public sealed partial class Books
{
    /// <summary>Is the selling of coins shut, all of it or for this country? An order from a pack names no country: only the whole counts.</summary>
    static Task<bool> Closed(Tx t, string? country, string way = "coins") => t.One<bool>("select exists (select from till.shut where shut and (what = 'way' and name = @way or what = 'country' and name = @country))", new { country, way });
    public static async Task<bool> ClosedFor(Tx t, long id) => await Closed(t, await t.One<string>("select country from till.orders where id = @id", new { id }));
    static Task SetShut(Tx t, ShutEntry e, DateTimeOffset at) => t.Do("insert into till.shut (what, name, shut, by_whom, reason, at) values (@What, @Name, @Shut, @By, @Reason, @at) on conflict (what, name) do update set shut = @Shut, by_whom = @By, reason = @Reason, at = @at", new { e.What, e.Name, e.Shut, e.By, e.Reason, at });
}
