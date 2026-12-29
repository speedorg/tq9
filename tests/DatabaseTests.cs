using Online.Kit;

namespace Online.Tests;

/// <summary>A place drops only databases that it made itself.</summary>
public sealed class OwnDatabases
{
    static Task<List<string>> All() => Pg.Names("select datname from pg_database");

    [Fact] public async Task SamePlaceNewName()
    {
        var first = await Own.New(start: false); await first.Remove(); var next = await Stack.Make(first.Name);
        try { Assert.NotEqual(first.Database, next.Database); Assert.Equal(next.Database, Stack.Find(next.Name)!.Database); } finally { await next.Remove(); }
    }
    [Fact] public async Task NothingOfItStays()
    {
        var s = await Own.New(start: false); foreach (var copy in new[] { "before", "copy", "after" }) await s.Backup(copy);
        await s.Restore("before"); await Pg.Sql(await Pg.Admin(), $"create database {s.Database}_copy_new");        // ended in the middle of a copy
        File.Delete(Path.Combine(s.Folder, "stack.json")); await Stack.Rest(s.Name)!.Remove(); Assert.DoesNotContain(await All(), d => d.StartsWith(s.Database));
    }
    /// <summary>Somebody else's database has come to bear one of our names.</summary>
    [Theory, InlineData("_copy_notes", false), InlineData("_copy", false), InlineData("_copy", true), InlineData("_copy_new", true)]
    public async Task AnotherOneSurvives(string end, bool backup)
    {
        var s = await Own.New(start: false); await using var other = await Own.Make(start: false); var foreign = s.Database + end; var admin = await Pg.Admin();
        await Pg.Sql(admin, $"alter database {other.Stack.Database} rename to {foreign}");
        try { if (backup) await Assert.ThrowsAsync<InvalidOperationException>(() => s.Backup()); else await s.Remove(); Assert.Contains(foreign, await All()); }
        finally { await Pg.Sql(admin, $"alter database {foreign} rename to {other.Stack.Database}"); if (backup) await s.Remove(); }
    }
    /// <summary>A place from before the names were written down: its folder goes, its database is only named.</summary>
    [Fact] public async Task PlaceWithoutAName()
    {
        var s = await Own.New(start: false); var file = Path.Combine(s.Folder, "database.txt"); var name = File.ReadAllText(file); File.Delete(file);
        try { await Assert.ThrowsAsync<InvalidOperationException>(() => s.Backup()); await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.Remove("")); await Stack.Find(s.Name)!.Remove(); Assert.False(Directory.Exists(s.Folder)); Assert.Contains(name, await All()); } finally { await Databases.Remove(name); }
    }
}
