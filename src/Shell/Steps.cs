namespace Online.Shell;

/// <summary>The numbered steps of db/ that this program was built with (SHELL-9).</summary>
public static class Steps
{
    public sealed record Step(string Name, string Sql);
    public static IReadOnlyList<Step> All { get; } = [.. typeof(Steps).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql")).Order(StringComparer.Ordinal).Select(n =>
    {
        using var r = new StreamReader(typeof(Steps).Assembly.GetManifestResourceStream(n)!); return new Step(n, r.ReadToEnd());
    })];
}
