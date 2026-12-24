using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Online.Bans;
using Online.Communities;
using Online.Deletion;
using Online.Door;
using Online.Front;
using Online.Pass;
using Online.Shell;

// Door                     serves
// Door tables              prints the SQL of the login tables (db/001 is made from it)
// Door open [--journal-is-lost]   opens after a restore
if (args is ["tables"])
{
    using var m = new Tables(new DbContextOptionsBuilder<Tables>().UseNpgsql("Host=nowhere").Options);
    Console.Write(m.Database.GenerateCreateScript().Replace("\r", "")); return 0;
}

var b = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
Settings set; KeyFolder keys;
try
{
    set = b.Configuration.GetSection("Online").Get<Settings>() ?? new();
    if (!Regex.IsMatch(set.World, "^[a-z0-9-]{2,30}$")) throw new InvalidOperationException("World has no name");
    if (set.Database == "" || set.Journal == "") throw new InvalidOperationException("Database or Journal is not set");
    if (b.Configuration["Online:Real"] == null) throw new InvalidOperationException("Real is not set: true for the real place, false for a test place");
    if (set.Real && set.World.Contains("test")) throw new InvalidOperationException("the real place must not carry the name of a test place");
    keys = new KeyFolder(set.Keys);
}
catch (InvalidOperationException e) { Console.Error.WriteLine("REFUSED TO START: " + e.Message); return 3; }

b.Logging.ClearProviders().AddSimpleConsole(o => { o.SingleLine = true; o.UseUtcTimestamp = true; o.TimestampFormat = "HH:mm:ss.fff "; });
b.Logging.SetMinimumLevel(LogLevel.Warning).AddFilter("Online", LogLevel.Information).AddFilter("OpenIddict", LogLevel.Error)
    .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.None).AddFilter("Microsoft.AspNetCore.Diagnostics", LogLevel.Critical);
b.WebHost.UseKestrelCore().ConfigureKestrel(k =>
{
    k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 16 * 1024; k.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(5);
    if (set.Port > 0) k.Listen(IPAddress.Parse(set.Address), set.Port);
    if (set.StaffPort > 0) k.Listen(IPAddress.Loopback, set.StaffPort);
});

var line = new NpgsqlConnectionStringBuilder(set.Database)
{
    MaxPoolSize = set.Connections, Timeout = 5, CommandTimeout = args is ["open", ..] ? 0 : 10, ApplicationName = "door-" + set.Copy, MaxAutoPrepare = 60, KeepAlive = 10,
    // opening after a restore goes through whole tables and must not be cut off
    Options = $"-c statement_timeout={(args is ["open", ..] ? 0 : 5000)} -c lock_timeout=3000 -c idle_in_transaction_session_timeout=10000",
};
var s = b.Services;
s.AddSingleton(set).AddSingleton(keys).AddSingleton<Chance>().AddSingleton<TimeProvider, Clock>();
s.AddSingleton(NpgsqlDataSource.Create(line)).AddSingleton<Work>().AddSingleton(new JournalFile(set.Journal));
s.AddDbContextPool<Tables>((p, o) => o.UseNpgsql(p.GetRequiredService<NpgsqlDataSource>()));
s.AddSingleton<Accounts>().AddSingleton<Challenges>().AddSingleton<Places>().AddSingleton<Passes>().AddSingleton<Cases>().AddSingleton<Forgetting>().AddSingleton<Restore>();
s.AddSingleton<ITicketOpener>(set.Real ? new NoTickets() : new StandInTickets(keys.Store));
s.AddSingleton<Gate>().AddHostedService(p => p.GetRequiredService<Gate>()).AddHostedService<Rounds>();
s.AddAuthentication(); s.AddRouting();
Sessions.Add(s, set, keys); Requests.Limits(s, set);
if (set.BehindProxy) s.Configure<ForwardedHeadersOptions>(o => { o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto; o.ForwardLimit = 1; if (set.Proxy != "") o.KnownProxies.Add(IPAddress.Parse(set.Proxy)); });
if (set.Traces != "")
    s.AddOpenTelemetry().ConfigureResource(r => r.AddService("door", serviceInstanceId: set.Copy)).WithTracing(t =>
    {
        t.AddSource("Online").AddNpgsql().AddAspNetCoreInstrumentation().SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(set.TraceShare)));
        t.AddProcessor(new BatchActivityExportProcessor(new TraceFile(Path.Combine(set.Traces, set.Copy + ".jsonl")), maxQueueSize: 20_000, scheduledDelayMilliseconds: 500, maxExportBatchSize: 2_000));
        if (Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT") != null) t.AddOtlpExporter();
    });

var app = b.Build();
if (args is ["open", ..])
{
    var said = await app.Services.GetRequiredService<Restore>().Open(args.Contains("--journal-is-lost"));
    Console.WriteLine(said); return said.StartsWith("open") ? 0 : 4;
}
if (set.Port == 0 || set.StaffPort == 0) { Console.Error.WriteLine("REFUSED TO START: Port or StaffPort is not set"); return 3; }
if (set.BehindProxy) app.UseForwardedHeaders();
app.Use((h, n) => Requests.Outer(h, n));
app.UseRouting(); app.UseRateLimiter();
app.Use((h, n) => Sessions.Around(h, n));
app.UseAuthentication();
Requests.Map(app, set);
await app.StartAsync();
var gate = app.Services.GetRequiredService<Gate>();
for (var i = 0; i < 50 && gate.Why == "starting"; i++) if (!await gate.Push()) await Task.Delay(100);
Console.WriteLine($"READY {set.Port} {gate.Why}");
await app.WaitForShutdownAsync();
return 0;

/// <summary>What every copy does again and again: list, keys, sweeping. All of it can be thrown away and done anew.</summary>
sealed class Rounds(Work work, Places places, Passes passes, Accounts accounts, Gate gate, ILogger<Rounds> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        for (var n = 0; !stop.IsCancellationRequested; n++)
        {
            try
            {
                if (gate.Open) await work.In(async t => { await passes.LoadKeys(t); await places.MakeList(t); if (n % 600 == 60) await accounts.Sweep(t); return 0; }, stop: stop);
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException) { log.LogWarning("round: {Why}", e.Message); }
            try { await Task.Delay(gate.Open && passes.Ready ? Places.ListSeconds * 1000 : 200, stop); } catch (OperationCanceledException) { return; }
        }
    }
}
