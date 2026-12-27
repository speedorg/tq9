using System.Runtime.CompilerServices;
using Online.Contract;
using Online.Kit;
[assembly: AssemblyFixture(typeof(Online.Tests.Shared))]
[assembly: CaptureConsole]

namespace Online.Tests;

/// <summary>One backend with two copies for all tests that do not move the clock and break nothing.</summary>
public sealed class Shared : IAsyncLifetime
{
    public Stack Stack { get; private set; } = null!;
    public Client C { get; private set; } = null!;
    public async ValueTask InitializeAsync() { Stack = await Own.New(); C = new Client(Stack) { Patience = 12 }; }
    public async ValueTask DisposeAsync() => await Own.End(Stack);
}

/// <summary>A backend for one test alone.</summary>
public sealed class Own : IAsyncDisposable
{
    public required Stack Stack { get; init; }
    public required Client C { get; init; }
    public static async Task<Own> Make(Dictionary<string, string>? more = null, bool start = true, bool keeper = false) { var s = await New(more, start, keeper: keeper); return new Own { Stack = s, C = new Client(s) { Patience = 12 } }; }
    public static async Task<Stack> New(Dictionary<string, string>? more = null, bool start = true, bool till = false, bool keeper = false)
    {
        var s = await Stack.Make("t" + Guid.NewGuid().ToString("N")[..8], 0, more, till, keeper);
        if (start) try { foreach (var said in await s.StartAll()) Assert.StartsWith("READY", said); } catch { await End(s); throw; }          // else its programs run on for ever
        return s;
    }
    public static async Task End(Stack s) { if (Environment.GetEnvironmentVariable("ONLINE_KEEP") == null) await s.Remove(); else s.KillAll(); }
    public async ValueTask DisposeAsync() => await End(Stack);
}

public abstract class Backend(Shared s)
{
    protected Client C => s.C;
    protected Stack Stack => s.Stack;
    /// <summary>A store number nobody else uses.</summary>
    protected static string Name([CallerMemberName] string of = "") => of + "-" + Guid.NewGuid().ToString("N")[..10];
    protected Task<Person> Somebody([CallerMemberName] string of = "") => C.Enter(Name(of));
    protected static async Task<T[]> AtOnce<T>(int n, Func<int, Task<T>> one)
    {
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var all = Enumerable.Range(0, n).Select(async i => { await go.Task; return await one(i); }).ToArray(); go.SetResult(); return await Task.WhenAll(all);
    }
}

public static class Say
{
    public static void Is<T>(string? refusal, Said<T> a) => Assert.True(refusal == a.Refusal, $"wanted {refusal ?? "yes"}, got {a.Refusal ?? "yes"} (trace {a.Trace})");
    public static void Yes<T>(Said<T> a) => Is(null, a);
}

public sealed class DatabaseCleanup
{
    [Fact] public async Task ReusingAPlaceGetsAFreshDatabaseName()
    {
        var first = await Own.New(start: false);
        await first.Remove();
        var next = await Stack.Make(first.Name);
        try { Assert.NotEqual(first.Database, next.Database); }
        finally { await next.Remove(); }
    }

    [Fact] public async Task ResetRemovesEveryBackupAfterReload()
    {
        var s = await Own.New(start: false);
        foreach (var copy in new[] { "before", "copy", "copyvo" }) await s.Backup(copy);
        await s.Restore("before");
        await s.Backup();
        await Stack.Rest(s.Name)!.Remove();
        var left = await Pg.Names("select datname from pg_database");
        foreach (var suffix in new[] { "", "_before", "_copy", "_copyvo" }) Assert.DoesNotContain(s.Database + suffix, left);
    }

    [Theory]
    [InlineData("_copy_notes", false)]
    [InlineData("_copy", false)]
    [InlineData("_copy_new", false)]
    [InlineData("_copy", true)]
    [InlineData("_copy_new", true)]
    public async Task AnotherDatabaseSurvives(string suffix, bool backup)
    {
        var s = await Own.New(start: false);
        await using var other = await Own.Make(start: false);
        var foreign = s.Database + suffix;
        var admin = await Pg.Admin();
        var oid = await other.Stack.Ask<uint>("select oid from pg_database where datname = current_database()");
        await Pg.Sql(admin, $"alter database {other.Stack.Database} rename to {foreign}");
        try
        {
            if (backup) await Assert.ThrowsAsync<InvalidOperationException>(() => s.Backup());
            else await Stack.Rest(s.Name)!.Remove();
            Assert.Contains(foreign, await Pg.Names($"select datname from pg_database where oid = {oid}"));
        }
        finally
        {
            if ((await Pg.Names("select datname from pg_database")).Contains(foreign))
                await Pg.Sql(admin, $"alter database {foreign} rename to {other.Stack.Database}");
            if (backup) await s.Remove();
        }
    }
}
