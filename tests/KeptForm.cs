using System.Reflection;
using System.Runtime.Loader;

namespace Online.Tests;

/// <summary>What the journal keeps, as a built program sees it: every type that is called ...Entry, the line around it, and what lies in them, each with its fields (SHELL-19).</summary>
static class KeptForm
{
    static readonly string[] Programs = ["Online.Door", "Online.Till", "Online.Shell"];
    /// <summary>A place of its own for a build: both have types of the same names.</summary>
    sealed class Build(string folder) : AssemblyLoadContext(isCollectible: true)
    {
        public Assembly Of(string name) => LoadFromAssemblyPath(At(name));
        string At(string name) => Path.Combine(folder, name + ".dll");
        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name!.StartsWith("Online.")) return Of(name.Name);
            try { return Default.LoadFromAssemblyName(name); } catch (FileNotFoundException) when (File.Exists(At(name.Name))) { return Of(name.Name); }
        }
    }
    public static Dictionary<string, string[]> Of(string folder)
    {
        var build = new Build(folder); var kept = new Dictionary<string, string[]>();
        foreach (var t in Programs.SelectMany(p => build.Of(p).GetTypes()).Where(t => t.Name.EndsWith("Entry") || t.FullName == "Online.Shell.Line")) Keep(t);
        build.Unload(); return kept;
        void Keep(Type t)
        {
            foreach (var x in t.GenericTypeArguments) Keep(x);
            if (t.HasElementType) { Keep(t.GetElementType()!); return; }
            if (t.IsEnum || t.Assembly.GetName().Name?.StartsWith("Online.") != true || kept.ContainsKey(t.FullName!)) return;
            var fields = t.GetProperties(BindingFlags.Public | BindingFlags.Instance); var nulls = new NullabilityInfoContext(); kept[t.FullName!] = [.. fields.Select(f => $"{f.Name}: {Nullable.GetUnderlyingType(f.PropertyType) ?? f.PropertyType}" + (Nullable.GetUnderlyingType(f.PropertyType) != null || !f.PropertyType.IsValueType && nulls.Create(f).ReadState == NullabilityState.Nullable ? "?" : "")).Order(StringComparer.Ordinal)];
            foreach (var f in fields) Keep(f.PropertyType);
        }
    }
    /// <summary>"+ GiftEntry.Text: String" = today's has it and yesterday's does not, "- " = the other way round. A type that only today's knows stands there by its name alone.</summary>
    public static string[] Differences(Dictionary<string, string[]> old, Dictionary<string, string[]> now) =>
        [.. old.SelectMany(o => now.GetValueOrDefault(o.Key, []) is var has ? has.Except(o.Value).Select(f => $"+ {o.Key}.{f}").Concat(o.Value.Except(has).Select(f => $"- {o.Key}.{f}")) : []), .. now.Keys.Except(old.Keys).Select(k => "+ " + k)];
}
