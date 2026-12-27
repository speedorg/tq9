using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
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
        var w = Stopwatch.StartNew(); foreach (var x in All) while ((await Ask(s, x, "ready")).Status != status) { Assert.True(w.Elapsed.TotalSeconds < 5, $"{x} ready is not {status} after {w.Elapsed}"); await Task.Delay(100); }
        foreach (var x in All) { await Is(s, x, "ready", status, refusal); await Is(s, x, "live", 200); await Is(s, x, "well", 200); }
    }
    static Task<long> Looking(Stack s) => s.Ask<long>($"select count(*) from pg_stat_activity where datname = '{s.Database}' and application_name like 'ready-%'");

    [Fact] public async Task DatabaseAwayAndBack()
    {
        await using var o = await OwnTill.Make(); var s = o.Stack; await Becomes(s, 200);
        // however many ask, each program has one connection for it
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 400).Select(i => Ask(s, All[i % 4], "ready"))), a => Assert.Equal(200, a.Status)); Assert.InRange(await Looking(s), 1, 4);
        await s.DatabaseAway(true); await Becomes(s, 503, Refusals.TryAgain); await s.DatabaseAway(false); await Becomes(s, 200); Say.Yes(await new Client(s) { Patience = 12 }.TryEnter(new Person("kim")));
    }
    [Fact] public async Task ShutIsNotReady()
    {
        await using var o = await OwnTill.Make(); var s = o.Stack; await s.Sql("update shell.gate set open = false, why = 'tested'; update till.gate set open = false, why = 'tested'"); await Becomes(s, 503, Refusals.Shut);
    }
    /// <summary>It takes the call and then says nothing. All who ask hear no in time, and it is called once, not once for each of them.</summary>
    [Fact] public async Task FrozenDatabaseKeepsNobodyWaiting()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var calls = 0; var held = new List<TcpClient>();
        var taking = Task.Run(async () => { try { for (; ; ) { held.Add(await l.AcceptTcpClientAsync()); Interlocked.Increment(ref calls); } } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } });
        await using (var look = new Look($"Host=127.0.0.1;Port={((IPEndPoint)l.LocalEndpoint).Port};Username=x;Password=x;Database=x", "x", TimeProvider.System, NullLogger.Instance))
        {
            var w = Stopwatch.StartNew(); Assert.All(await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => look.Answers())), a => Assert.False(a)); Assert.True(w.Elapsed.TotalSeconds < 4, "waited " + w.Elapsed); Assert.InRange(Volatile.Read(ref calls), 1, 2);
        }
        l.Stop(); await taking; held.ForEach(x => x.Dispose());
    }
    /// <summary>As when this PostgreSQL is suddenly the second one, that only follows. Whoever hears yes finds it there afterwards; here nobody may hear it.</summary>
    [Fact] public async Task DatabaseTakesNothing()
    {
        await using var o = await OwnTill.Make(); var (s, c, t) = (o.Stack, new Client(o.Stack), new Shopping(o.Stack) { Patience = 0 }); var kim = await o.Enter(); var rows = await Rows();
        await ReadOnly(true);
        foreach (var _ in Enumerable.Range(0, 5))
        {
            Say.Is(Refusals.TryAgain, await c.TryEnter(new Person("lee"))); Say.Is(Refusals.TryAgain, await c.Again(kim.Refresh)); Say.Is(Refusals.TryAgain, await c.Ban(kim.Account)); Say.Is(Refusals.TryAgain, await c.Delete(kim, true));
            Say.Is(Refusals.TryAgain, await c.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))); Say.Is(Refusals.TryAgain, await t.Buy(Guid.Parse(kim.Account)));
        }
        await Becomes(s, 503, Refusals.TryAgain); Assert.Equal(rows, await Rows());
        await ReadOnly(false); await Becomes(s, 200); c = new Client(s) { Patience = 12 }; Say.Yes(await c.Me(kim)); Say.Yes(await c.Again(kim.Refresh)); Say.Yes(await c.Ban(kim.Account)); Say.Yes(await c.TryEnter(new Person("lee")));

        async Task<string> Rows() => $"{await s.Ask<long>("select count(*) from door.account")} accounts, {await s.Ask<long>("select count(*) from bans.ban_case")} bans, {await s.Ask<long>("select count(*) from till.orders")} orders, {await s.Ask<long>("select count(*) from shell.journal where kind <> 'buyer'")} acts";
        async Task ReadOnly(bool on)
        {
            var a = await Pg.Admin(); await Pg.Sql(a, $"alter database {s.Database} {(on ? "set default_transaction_read_only = on" : "reset default_transaction_read_only")}"); await Pg.Sql(a, $"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{s.Database}'");
        }
    }
}
