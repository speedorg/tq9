using System.Text;
using System.Text.Json;

namespace Online.Kit;

public sealed record Span(string Trace, string Id, string Parent, string Name, DateTime At, double Ms, bool Bad, Dictionary<string, string?> Tags, string[] Events, string Copy);

/// <summary>Reads the trace lines without a web page (SHELL-11).</summary>
public static class Traces
{
    public static IEnumerable<Span> All(string folder)
    {
        foreach (var f in Directory.EnumerateFiles(folder, "*.jsonl"))
        {
            using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (r.ReadLine() is { } l)
            {
                Span s;
                try
                {
                    using var d = JsonDocument.Parse(l); var e = d.RootElement; string T(string n) => e.GetProperty(n).GetString()!;
                    s = new(T("trace"), T("span"), T("parent"), T("name"), e.GetProperty("at").GetDateTime(), e.GetProperty("ms").GetDouble(), e.GetProperty("bad").GetBoolean(),
                        e.GetProperty("tags").Deserialize<Dictionary<string, string?>>()!, e.GetProperty("events").Deserialize<string[]>()!, Path.GetFileNameWithoutExtension(f));
                }
                catch (JsonException) { continue; }          // the last line of a killed program
                yield return s;
            }
        }
    }
    static string Text(Span s) => s.Tags.GetValueOrDefault("db.query.text") ?? s.Tags.GetValueOrDefault("db.statement") ?? "";
    static string Short(string t, int most) { t = string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); return t.Length > most ? t[..most] + "..." : t; }

    /// <summary>One request from the call to the disk, as a tree. "last" = the newest whole request.</summary>
    public static string Tree(string folder, string trace)
    {
        var all = All(folder).ToList();
        if (trace == "last") trace = all.Where(s => s.Tags.ContainsKey("http.response.status_code")).MaxBy(s => s.At)?.Trace ?? "";
        var mine = all.Where(s => s.Trace == trace).OrderBy(s => s.At).ToList(); if (mine.Count == 0) return "no such trace (they are written every half second)";
        var ids = mine.Select(s => s.Id).ToHashSet(); var b = new StringBuilder($"trace {trace}, copy {mine[0].Copy}, {mine[0].At:HH:mm:ss.fff} UTC\n");
        void Show(Span s, int deep)
        {
            var more = s.Tags.GetValueOrDefault("http.response.status_code") is { } c ? $"  {s.Tags.GetValueOrDefault("url.path")} {c}" : Text(s) is { Length: > 0 } q ? "  " + Short(q, 110) : "";
            if (s.Tags.GetValueOrDefault("refusal") is { } no) more += "  NO: " + no;
            b.Append($"{(s.At - mine[0].At).TotalMilliseconds,8:0.0} {s.Ms,8:0.0} ms  {new string(' ', deep * 2)}{s.Name}{more}{(s.Bad ? "  BAD" : "")}{string.Concat(s.Events.Where(e => e != "received-first-response").Select(e => "  * " + e))}\n");
            foreach (var k in mine.Where(k => k.Parent == s.Id)) Show(k, deep + 1);
        }
        foreach (var top in mine.Where(s => !ids.Contains(s.Parent))) Show(top, 0);
        return b.ToString();
    }

    /// <summary>Where the time of one kind of request goes: own time of each step, summed over all of them.</summary>
    public static string Where(string folder, string path, DateTime since)
    {
        var all = All(folder).Where(s => s.At >= since).ToList();
        var tops = all.Where(s => s.Tags.GetValueOrDefault("url.path") == path).OrderBy(s => s.At).DistinctBy(s => s.Trace).ToDictionary(s => s.Trace);
        if (tops.Count == 0) return "no trace of " + path;
        // the door asks the till: that request hangs on a step nobody writes down, so it is hung on the door's own
        var mine = all.Where(s => tops.ContainsKey(s.Trace)).Select(s => s.Tags.ContainsKey("url.path") && s.Id != tops[s.Trace].Id ? s with { Parent = tops[s.Trace].Id } : s).ToList(); var inside = mine.GroupBy(s => (s.Trace, s.Parent)).ToDictionary(g => g.Key, g => g.Sum(s => s.Ms));
        var parts = mine.Select(s => (What: s.Tags.ContainsKey("url.path") ? "program itself (and waiting for a connection)" : Text(s) is { Length: > 0 } q ? Short(q, 90) : s.Name, Own: Math.Max(0, s.Ms - inside.GetValueOrDefault((s.Trace, s.Id)))));
        var b = new StringBuilder($"{path}: {tops.Count} requests, {tops.Values.Average(s => s.Ms):0.00} ms on average\n");
        foreach (var g in parts.GroupBy(p => p.What).OrderByDescending(g => g.Sum(p => p.Own)).Take(18)) b.Append($"{g.Sum(p => p.Own) / tops.Count,8:0.000} ms  {(double)g.Count() / tops.Count,5:0.0} x  {g.Key}\n");
        return b.ToString();
    }
}
