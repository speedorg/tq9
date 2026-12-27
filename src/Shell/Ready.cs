using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Npgsql;
using Online.Contract;

namespace Online.Shell;

/// <summary>May somebody be sent to this copy now? (SHELL-17) The reason goes into our log; whoever asks hears only the name of the "no".</summary>
public sealed class Ready(Gate gate, Look look) : IHealthCheck
{
    public static void Add(IServiceCollection s, Settings set) => s.AddSingleton(p => new Look(set.Database, set.Copy, async (c, t) =>
    {
        // the very question of every request: is this the database we know, and is it open
        var clock = p.GetRequiredService<TimeProvider>(); await p.GetRequiredService<Gate>().Same(new Tx(c, t, clock.GetUtcNow(), p.GetRequiredService<Chance>(), set.Books));
    }, p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<Look>>())).AddSingleton<Ready>().AddHealthChecks().AddCheck<Ready>("ready");

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken stop = default) =>
        (gate.Open ? await look.No() : Refusals.Shut) is { } no ? HealthCheckResult.Unhealthy(no) : HealthCheckResult.Healthy();

    /// <summary>live: the program answers, whatever else is broken; to start it anew would help nobody. ready: 503 = send nobody here.</summary>
    public static (string Path, IEndpointConventionBuilder Request)[] Map(WebApplication app)
    {
        (string, IEndpointConventionBuilder) One(string path, bool all) => (path, app.MapHealthChecks(path, new HealthCheckOptions { Predicate = _ => all, ResponseWriter = Write }).WithMetadata(new HttpMethodMetadata(["GET", "HEAD"])));
        return [One("/v1/live", false), One("/v1/ready", true)];
    }
    static Task Write(HttpContext h, HealthReport r) => r.Status == HealthStatus.Healthy ? h.Response.WriteAsJsonAsync(new Yes(), typeof(Yes), Json.Default)
        : Web.Refused(h, new Refuse(r.Entries.Values.First().Description ?? Refusals.TryAgain, 503) { RetryAfter = 2 });
}

/// <summary>Does the database answer, and does it take something in? One look at a time and at most one a second: all who ask meanwhile hear the same, and a frozen database keeps nobody waiting.
/// Each over a new connection: an old one would not hear that the database only reads now, or does so no longer.</summary>
/// <param name="ask">What else must be true; throws if it is not.</param>
public sealed class Look(string database, string copy, Func<NpgsqlConnection, NpgsqlTransaction, Task> ask, TimeProvider clock, ILogger log)
{
    static readonly TimeSpan Most = TimeSpan.FromSeconds(2), Fresh = TimeSpan.FromSeconds(1);
    readonly string line = new NpgsqlConnectionStringBuilder(database) { Pooling = false, Timeout = 2, CommandTimeout = 2, CancellationTimeout = 500, Options = "-c statement_timeout=2000 -c lock_timeout=1000", ApplicationName = "ready-" + copy }.ToString();
    readonly Lock one = new();
    Task<string?>? last; long began; string said = "";

    /// <summary>Null = yes.</summary>
    public async Task<string?> No()
    {
        Task<string?> look;
        lock (one)
        {
            if (last == null || last.IsCompleted && clock.GetElapsedTime(began) > Fresh) { began = clock.GetTimestamp(); last = Task.Run(Ask); }
            look = last;
        }
        // one that takes longer goes on by itself, and nobody begins a second one beside it
        try { return await look.WaitAsync(Most); } catch (TimeoutException) { return Refusals.TryAgain; }
    }
    async Task<string?> Ask()
    {
        string? no = null; var why = "";
        try
        {
            await using var c = new NpgsqlConnection(line); await c.OpenAsync(); await using var t = await c.BeginTransactionAsync();
            await using (var q = new NpgsqlCommand("select current_setting('transaction_read_only') = 'off'", c, t)) if (await q.ExecuteScalarAsync() is not true) (no, why) = (Refusals.TryAgain, "the database takes nothing in");
            if (no == null) await ask(c, t);
        }
        catch (Refuse e) { (no, why) = (e.Refusal, e.Refusal); }
        catch (Exception e) { (no, why) = (Refusals.TryAgain, e.GetBaseException().Message); }        // whatever it is: no answer is no yes
        if (why != said) { if (no == null) log.LogInformation("ready again"); else log.LogWarning("not ready: {Why}", why); said = why; }
        return no;
    }
}
