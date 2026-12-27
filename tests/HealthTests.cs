using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;

namespace Online.Tests;

/// <summary>What a machine in front of us asks each second: does the program live, and may it send somebody here (SHELL-17). And a database that takes nothing in (SHELL-12).</summary>
public sealed class Health
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 400 }) { Timeout = TimeSpan.FromSeconds(5) };
    static readonly string[] All = [.. Stack.Copies, .. Stack.Tills];
    static async Task<(int Status, string Text)> Ask(Stack s, string copy, string what) { using var a = await Http.GetAsync(s.Address(copy) + "/v1/" + what); return ((int)a.StatusCode, await a.Content.ReadAsStringAsync()); }
    static async Task Is(Stack s, string copy, string what, int status, string? refusal = null)
    {
        var (got, text) = await Ask(s, copy, what); Assert.True(got == status, $"{copy} {what}: wanted {status}, got {got} {text}");
        // the name of the "no" and when to ask again, nothing else
        if (refusal != null) { var no = JsonDocument.Parse(text).RootElement; Assert.Equal(refusal, no.GetProperty("refusal").GetString()); Assert.Equal(["refusal", "retryAfter"], no.EnumerateObject().Where(f => f.Value.ValueKind != JsonValueKind.Null).Select(f => f.Name).Order()); }
    }
    static async Task Becomes(Stack s, int status, string? refusal = null)
    {
        // all of them at once, and one time for all
        var w = Stopwatch.StartNew(); await Task.WhenAll(All.Select(async x => { while ((await Ask(s, x, "ready")).Status != status && w.Elapsed.TotalSeconds < 6) await Task.Delay(100); })); Assert.True(w.Elapsed.TotalSeconds < 5, $"not {status} after {w.Elapsed}");
        foreach (var x in All) { await Is(s, x, "ready", status, refusal); await Is(s, x, "live", 200); await Is(s, x, "well", 200); }
    }

    [Fact] public async Task DatabaseAwayAndBack()
    {
        await using var o = await OwnTill.Make(); var s = o.Stack; await Becomes(s, 200);
        await s.DatabaseAway(true); await Becomes(s, 503, Refusals.TryAgain); await s.DatabaseAway(false); await Becomes(s, 200); Say.Yes(await new Client(s) { Patience = 12 }.TryEnter(new Person("kim")));
    }
    [Fact] public async Task ShutIsNotReady()
    {
        await using var o = await OwnTill.Make(); var s = o.Stack; await s.Sql("update shell.gate set open = false, why = 'tested'; update till.gate set open = false, why = 'tested'"); await Becomes(s, 503, Refusals.Shut);
    }
    /// <summary>The program cannot look at its gate because somebody holds the lock, and thinks it is open. The database says that it is shut.</summary>
    [Fact] public async Task GateShutBehindOurBack()
    {
        await using var o = await OwnTill.Make(); var s = o.Stack; await using var x = new NpgsqlConnection(await s.AdminLine()); await x.OpenAsync();
        await using (var q = new NpgsqlCommand("select pg_advisory_lock(7101), pg_advisory_lock(7102)", x)) await q.ExecuteNonQueryAsync();
        await s.Sql("update shell.gate set open = false, why = 'tested'; update till.gate set open = false, why = 'tested'"); await Becomes(s, 503, Refusals.Shut);
    }
    /// <summary>All who ask hear no in time, and one look goes out, not one for each of them.</summary>
    [Fact] public async Task FrozenDatabaseKeepsNobodyWaiting()
    {
        // it takes the call and then says nothing
        using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); await Hears(new Look($"Host=127.0.0.1;Port={((IPEndPoint)l.LocalEndpoint).Port};Username=x;Password=x;Database=x", "x", (_, _) => Task.CompletedTask, TimeProvider.System, NullLogger.Instance), Refusals.TryAgain);
        // it is asked, and the answer takes long
        var asked = 0; var line = await Pg.Admin(); await Hears(new Look(line, "x", (_, _) => { Interlocked.Increment(ref asked); return Task.Delay(8000); }, TimeProvider.System, NullLogger.Instance), Refusals.TryAgain); Assert.Equal(1, asked);
        // a good one is asked again only after a second
        asked = 0; var good = new Look(line, "x", (_, _) => { Interlocked.Increment(ref asked); return Task.CompletedTask; }, TimeProvider.System, NullLogger.Instance); var w = Stopwatch.StartNew(); while (w.Elapsed.TotalSeconds < 2.5) { Assert.Null(await good.No()); await Task.Delay(5); } Assert.InRange(asked, 2, 3);

        static async Task Hears(Look look, string no)
        {
            // the second time while the first look may still be out
            for (var i = 0; i < 2; i++) { var w = Stopwatch.StartNew(); Assert.All(await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => look.No())), a => Assert.Equal(no, a)); Assert.True(w.Elapsed.TotalSeconds < 3, "waited " + w.Elapsed); }
        }
    }
    /// <summary>As when this PostgreSQL is suddenly the second one, that only follows. Whoever hears yes finds it there afterwards; here nobody may hear it.</summary>
    [Fact] public async Task DatabaseTakesNothing()
    {
        await using var o = await OwnTill.Make(); var (s, c, t) = (o.Stack, new Client(o.Stack), new Shopping(o.Stack) { Patience = 0 }); var kim = await o.Enter(); var rows = await Rows(); await Becomes(s, 200);
        await ReadOnly(true);
        foreach (var _ in Enumerable.Range(0, 5))
        {
            Later(await c.TryEnter(new Person("lee"))); Later(await c.Again(kim.Refresh)); Later(await c.Ban(kim.Account)); Later(await c.Delete(kim, true));
            Later(await c.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))); Later(await t.Buy(Guid.Parse(kim.Account)));
        }
        await Becomes(s, 503, Refusals.TryAgain); Assert.Equal(rows, await Rows());
        await ReadOnly(false); await Becomes(s, 200); c = new Client(s) { Patience = 12 }; Say.Yes(await c.Me(kim)); Say.Yes(await c.Again(kim.Refresh)); Say.Yes(await c.Ban(kim.Account)); Say.Yes(await c.TryEnter(new Person("lee")));

        static void Later<T>(Said<T> a) { Say.Is(Refusals.TryAgain, a); Assert.Equal(503, a.Status); Assert.True(a.No!.RetryAfter > 0); }
        async Task<string> Rows() => $"{await s.Ask<long>("select count(*) from door.account")} accounts, {await s.Ask<long>("select count(*) from bans.ban_case")} bans, {await s.Ask<long>("select count(*) from till.orders")} orders, {await s.Ask<long>("select count(*) from shell.journal where kind <> 'buyer'")} acts";
        async Task ReadOnly(bool on)
        {
            var a = await Pg.Admin(); await Pg.Sql(a, $"alter database {s.Database} {(on ? "set default_transaction_read_only = on" : "reset default_transaction_read_only")}"); await Pg.Sql(a, $"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{s.Database}' and application_name not like 'ready-%'");        // ready must notice by itself
        }
    }
}
