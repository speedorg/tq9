using Online.Contract;
using Online.Shell;
using System.Text.Json;

namespace Online.Till;

/// <param name="What">way or country</param>
public sealed record ShutEntry(string What, string Name, bool Shut, string By, string Reason);

// What staff shut, each by itself (TILL-24). Spending and giving back ask nothing of this
public sealed partial class Books
{
    /// <summary>Is the selling of coins shut, all of it or for this country, or the paying together? An order that the program before this one made from a pack names no country: only the whole counts.</summary>
    static Task<bool> Closed(Tx t, string? country, string way = "coins") => t.One<bool>("select exists (select from till.shut where shut and (what = 'way' and name = @way or what = 'country' and name = @country))", new { country, way });
    public static async Task<bool> ClosedFor(Tx t, long id) => await Closed(t, await t.One<string>("select country from till.orders where id = @id", new { id }));
    static readonly string[] Ways = ["coins", "share"];
    public static async Task Shut(Tx t, ShutEntry e, Guid request)
    {
        if (!(e.What == "way" && Ways.Contains(e.Name) || e.What == "country" && e.Name.Length == 2 && e.Name.All(char.IsAsciiLetterUpper))) throw new Refuse(Refusals.BadRequest);
        await t.Do("select one from till.sales for update");
        if (await t.Did(request, "shut", "name", e.Name))
        {
            if (JsonSerializer.Deserialize<ShutEntry>((await t.One<string>("select body from till.journal where id = @request", new { request }))!, JournalFile.Form) != e) throw new Refuse(Refusals.BadRequest);
            return;
        }
        await t.Journal("shut", e, request); await SetShut(t, e, t.Now);
    }
    static async Task<ShutRow[]> WhatIsShut(Tx t) =>
        [.. (await t.Many<(string What, string Name, string By, string Reason, DateTimeOffset At)>("select what, name, by_whom, reason, at from till.shut where shut order by what, name")).Select(x => new ShutRow(x.What, x.Name, x.By, x.Reason, x.At))];
    static Task SetShut(Tx t, ShutEntry e, DateTimeOffset at) => t.Do("insert into till.shut (what, name, shut, by_whom, reason, at) values (@What, @Name, @Shut, @By, @Reason, @at) on conflict (what, name) do update set shut = @Shut, by_whom = @By, reason = @Reason, at = @at", new { e.What, e.Name, e.Shut, e.By, e.Reason, at });
}
