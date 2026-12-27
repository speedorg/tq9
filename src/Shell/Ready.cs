using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Npgsql;
using Online.Contract;

namespace Online.Shell;

/// <summary>May somebody be sent to this copy now? (SHELL-17) The reason goes into our log; whoever asks hears only the name of the "no".</summary>
public sealed class Ready(Gate gate, Look look) : IHealthCheck
{
    public static void Add(IServiceCollection s, Settings set) =>
        s.AddSingleton(p => new Look(set.Database, set.Copy, p.GetRequiredService<TimeProvider>(), p.GetRequiredService<ILogger<Look>>())).AddSingleton<Ready>().AddHealthChecks().AddCheck<Ready>("ready");

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken stop = default) =>
        !gate.Open ? HealthCheckResult.Unhealthy(Refusals.Shut) : await look.Answers() ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(Refusals.TryAgain);

    /// <summary>live: the program answers, whatever else is broken; to start it anew would help nobody. ready: 503 = send nobody here.</summary>
    public static (string Path, IEndpointConventionBuilder Request)[] Map(WebApplication app)
    {
        (string, IEndpointConventionBuilder) One(string path, bool all) => (path, app.MapHealthChecks(path, new HealthCheckOptions { Predicate = _ => all, ResponseWriter = Write }));
        return [One("/v1/live", false), One("/v1/ready", true)];
    }
    static Task Write(HttpContext h, HealthReport r) => r.Status == HealthStatus.Healthy ? h.Response.WriteAsJsonAsync(new Yes(), typeof(Yes), Json.Default)
        : Web.Refused(h, new Refuse(r.Entries.Values.First().Description ?? Refusals.TryAgain, 503) { RetryAfter = 2 });
}

/// <summary>Does the database answer, and does it take something in? One look at a time and at most one a second, over a connection of its own: all who ask meanwhile hear the same, and a frozen database keeps nobody waiting.</summary>
public sealed class Look(string database, string copy, TimeProvider clock, ILogger log) : IAsyncDisposable
{
    static readonly TimeSpan Most = TimeSpan.FromSeconds(2), Fresh = TimeSpan.FromSeconds(1);
    readonly NpgsqlDataSource db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(database) { MaxPoolSize = 1, Timeout = 2, CommandTimeout = 2, CancellationTimeout = 500, ApplicationName = "ready-" + copy });
    readonly Lock one = new();
    Task<bool>? last; long began; string said = "";

    public async Task<bool> Answers()
    {
        Task<bool> look;
        lock (one)
        {
            if (last == null || last.IsCompleted && clock.GetElapsedTime(began) > Fresh) { began = clock.GetTimestamp(); last = Task.Run(Ask); }
            look = last;
        }
        // one that takes longer goes on by itself, and nobody begins a second one beside it
        try { return await look.WaitAsync(Most); } catch (TimeoutException) { return false; }
    }
    async Task<bool> Ask()
    {
        var why = "";
        try
        {
            await using var c = await db.OpenConnectionAsync(); await using var q = c.CreateCommand(); q.CommandText = "select current_setting('transaction_read_only') = 'off'";
            if (await q.ExecuteScalarAsync() is not true) why = "the database takes nothing in";
        }
        catch (Exception e) { why = e.GetBaseException().Message; }        // whatever it is: no answer is no yes
        if (why != said) { if (why == "") log.LogInformation("ready again"); else log.LogWarning("not ready: {Why}", why); said = why; }
        return why == "";
    }
    public ValueTask DisposeAsync() => db.DisposeAsync();
}
