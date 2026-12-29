using Dapper;
using Npgsql;

namespace Online.Shell;

/// <summary>The numbered steps of db/ that this program was built with (SHELL-9).</summary>
public static class Steps
{
    /// <param name="Name">One that ends with .outside.sql runs outside a transaction (SHELL-18).</param>
    public sealed record Step(string Name, string Sql) { public bool Outside => Name.EndsWith(".outside.sql"); }
    public static IReadOnlyList<Step> All { get; } = [.. typeof(Steps).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order(StringComparer.Ordinal).Select(n =>
    {
        using var r = new StreamReader(typeof(Steps).Assembly.GetManifestResourceStream(n)!); return new Step(n, r.ReadToEnd());
    })];

    /// <summary>The steps this database has not seen, or null. More than we know of are no harm: a newer program is about to come, or has been here.</summary>
    public static async Task<string?> Missing(NpgsqlConnection c)
    {
        if (!await c.QuerySingleAsync<bool>("select coalesce(has_table_privilege(to_regclass('public.schemaversions'), 'select'), false)")) return "013-steps.sql and perhaps others, for it lets us see which ran";
        var there = (await c.QueryAsync<string>("select scriptname from public.schemaversions")).ToHashSet(); var no = All.Select(s => s.Name).Where(n => !there.Contains(n)).ToArray();
        return no.Length == 0 ? null : string.Join(", ", no);
    }
}
