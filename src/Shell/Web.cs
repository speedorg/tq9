using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Online.Contract;

namespace Online.Shell;

/// <summary>What every program of ours does the same way: how it starts, and how it says "no".</summary>
public static class Web
{
    /// <summary>Reads the settings; anything missing ends the start with one plain line.</summary>
    public static (WebApplicationBuilder, T)? Begin<T>(Action<WebApplicationBuilder, T> check) where T : Settings, new()
    {
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        try
        {
            var set = b.Configuration.GetSection("Online").Get<T>() ?? new();
            if (!Regex.IsMatch(set.World, "^[a-z0-9-]{2,30}$")) throw new InvalidOperationException("World has no name");
            if (set.Database == "" || set.Journal == "") throw new InvalidOperationException("Database or Journal is not set");
            if (b.Configuration["Online:Real"] == null) throw new InvalidOperationException("Real is not set: true for the real place, false for a test place");
            if (set.Real && set.World.Contains("test")) throw new InvalidOperationException("the real place must not carry the name of a test place");
            check(b, set); if (set.Journal.StartsWith("http")) KeyFile.Read(set.Keys, "keeper.key"); return (b, set);
        }
        catch (InvalidOperationException e) { Refused(e.Message); return null; }
    }
    public static int Refused(string why) { Console.Error.WriteLine("REFUSED TO START: " + why); return 3; }

    /// <param name="opening">Opening after a restore goes through whole tables and must not be cut off.</param>
    public static void Common(this WebApplicationBuilder b, Settings set, string name, bool opening)
    {
        b.Logging.ClearProviders().AddSimpleConsole(o => { o.SingleLine = true; o.UseUtcTimestamp = true; o.TimestampFormat = "HH:mm:ss.fff "; });
        b.Logging.SetMinimumLevel(LogLevel.Warning).AddFilter("Online", LogLevel.Information).AddFilter("OpenIddict", LogLevel.Error)
            .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None).AddFilter("Microsoft.AspNetCore.Diagnostics", LogLevel.Critical)
            .AddFilter("Microsoft.Extensions.Diagnostics.HealthChecks", LogLevel.None);        // a line at each question; ours come when something changes
        b.WebHost.UseKestrelCore().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 16 * 1024; k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
            if (set.Port > 0) k.Listen(IPAddress.Parse(set.Address), set.Port);
            if (set.StaffPort > 0) k.Listen(IPAddress.Loopback, set.StaffPort);
        });
        var line = new NpgsqlConnectionStringBuilder(set.Database)
        {
            MaxPoolSize = set.Connections, Timeout = 5, CommandTimeout = opening ? 0 : 10, ApplicationName = name + "-" + set.Copy, MaxAutoPrepare = 60, KeepAlive = 10,
            Options = $"-c statement_timeout={(opening ? 0 : 5000)} -c lock_timeout=3000 -c idle_in_transaction_session_timeout=10000",
        };
        var s = b.Services;
        s.AddSingleton(set).AddSingleton<Chance>().AddSingleton<TimeProvider, Clock>().AddSingleton(NpgsqlDataSource.Create(line)).AddSingleton<Work>().AddSingleton(JournalFile.At(set));
        s.AddSingleton<Gate>().AddHostedService(p => p.GetRequiredService<Gate>()).AddRouting(); Ready.Add(s, set);
        if (set.Traces != "")
            s.AddOpenTelemetry().ConfigureResource(r => r.AddService(name, serviceInstanceId: set.Copy)).WithTracing(t =>
            {
                t.AddSource("Online").AddNpgsql().AddAspNetCoreInstrumentation().SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(set.TraceShare)));
                t.AddProcessor(new BatchActivityExportProcessor(new TraceFile(Path.Combine(set.Traces, set.Copy + ".jsonl")), maxQueueSize: 20_000, scheduledDelayMilliseconds: 500, maxExportBatchSize: 2_000));
                if (Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT") != null) t.AddOtlpExporter();
            });
    }
    /// <summary>Starts, waits until the gate has looked once, says READY.</summary>
    public static async Task Serve(WebApplication app, Settings set)
    {
        await app.StartAsync();
        var gate = app.Services.GetRequiredService<Gate>();
        for (var i = 0; i < 50 && gate.Why == "starting"; i++) if (!await gate.Push()) await Task.Delay(100);
        Console.WriteLine($"READY {set.Port} {gate.Why}");
        await app.WaitForShutdownAsync();
    }

    public static T Of<T>(this HttpContext h) where T : notnull => h.RequestServices.GetRequiredService<T>();
    public static IResult Say<T>(T answer) => Results.Json(answer, typeof(T), Json.Default);
    /// <summary>TILL-25: a yes names every thing that ends, and on one order may hang as many as it has coins: a full purse of them. Everything else stays small.</summary>
    public static readonly Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute LongList = new(2 * 1024 * 1024);
    public static async Task<T> Body<T>(HttpContext h)
    {
        try { return await h.Request.ReadFromJsonAsync(typeof(T), Json.Default, h.RequestAborted) is T b ? b : throw new Refuse(Refusals.BadRequest); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or BadHttpRequestException) { throw new Refuse(Refusals.BadRequest); }
    }

    /// <summary>One transaction, in the database we know: not in an old copy that took its place while the question was on its way.</summary>
    public static Task<T> Act<T>(HttpContext h, Func<Tx, Task<T>> act, bool snapshot = false) => h.Of<Work>().In(async t => { await h.Of<Gate>().Same(t); return await act(t); }, snapshot: snapshot);
    /// <summary>If the act wrote to the journal, "yes" waits until the file has it (SHELL-2).</summary>
    public static async Task<T> Safely<T>(HttpContext h, Func<Tx, Task<T>> act, bool snapshot = false)
    {
        Guid? mine = null;
        var r = await Act(h, async t => { var x = await act(t); mine = t.Entry; return x; }, snapshot);
        return await h.Of<Gate>().Push(mine) ? r : throw new Refuse(Refusals.JournalAway, 503) { RetryAfter = 5 };
    }

    /// <summary>BAN-3: the inner port and a key of its own. From outside these requests do not even exist.</summary>
    public static void Inside(HttpContext h, int port, string word, byte[] key)
    {
        if (h.Connection.LocalPort != port) throw new Refuse(Refusals.BadRequest, 404);
        byte[] shown;
        try { shown = Convert.FromHexString(h.Request.Headers.Authorization.ToString().Replace(word + " ", "")); } catch (FormatException) { shown = []; }
        if (!CryptographicOperations.FixedTimeEquals(shown, key)) throw new Refuse(Refusals.BadKey, 401);
    }

    /// <summary>Around everything: the trace number, the gate, and a name for every "no".</summary>
    public static async Task Outer(HttpContext h, RequestDelegate next)
    {
        if (Activity.Current is { } a) h.Response.Headers[Heads.Trace] = a.TraceId.ToHexString();
        try
        {
            var g = h.Of<Gate>();
            if (!g.Open && h.Request.Path.Value?.ToLowerInvariant() is not ("/v1/well" or "/v1/live" or "/v1/ready" or "/staff/requests")) throw new Refuse(Refusals.Shut, 503) { RetryAfter = 10 };
            if (h.Request.Headers[Heads.Words] is { Count: > 0 } w && int.TryParse(w, out var n) && n < h.Of<Settings>().OldestWords) throw new Refuse(Refusals.OtherWords, 426);
            await next(h);
            if (h.Response is { HasStarted: false, StatusCode: 404 or 405 or 415, ContentLength: null, ContentType: null }) throw new Refuse(Refusals.BadRequest, h.Response.StatusCode);
        }
        catch (Refuse no) { await Refused(h, no); }
        catch (BadHttpRequestException e) { await Refused(h, new Refuse(Refusals.BadRequest, e.StatusCode)); }
        // a letter PostgreSQL cannot keep (the zero one) in any text
        catch (Exception e) when (Chain(e).OfType<PostgresException>().Any(p => p.SqlState is PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter)) { await Refused(h, new Refuse(Refusals.BadRequest)); }
        catch (Exception e) when (Away(e))
        {
            var why = e.GetBaseException().Message; Activity.Current?.AddEvent(new(why)); h.Of<ILogger<Refuse>>().LogWarning("try-again: {Path} {Why}", h.Request.Path, why); await Refused(h, new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 });
        }
    }
    /// <summary>The database is not there, is starting, is full, only reads (it was the second one until now, or is again), or a wait was too long. Everything else is our mistake and stays loud.</summary>
    static bool Away(Exception e) => e.GetBaseException() is TimeoutException or IOException or System.Net.Sockets.SocketException || Chain(e).OfType<NpgsqlException>().Any(n =>
        n is not PostgresException p || p.SqlState is ['5', '7' or '3' or '5' or '8', ..] or ['0', '8', ..] or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.ReadOnlySqlTransaction);
    static IEnumerable<Exception> Chain(Exception? e) { for (; e != null; e = e.InnerException) yield return e; }

    public static Task Refused(HttpContext h, Refuse no)
    {
        Activity.Current?.SetTag("refusal", no.Refusal);
        if (h.Response.HasStarted) return Task.CompletedTask;
        h.Response.Clear(); h.Response.StatusCode = no.Status;
        if (Activity.Current is { } a) h.Response.Headers[Heads.Trace] = a.TraceId.ToHexString();
        if (no.RetryAfter is { } s) h.Response.Headers.RetryAfter = s.ToString();
        return h.Response.WriteAsJsonAsync(no.Say(), typeof(No), Json.Default);
    }
}
