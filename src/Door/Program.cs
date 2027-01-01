using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Deletion;
using Online.Door;
using Online.Front;
using Online.Pass;
using Online.Seats;
using Online.Shell;
using Online.Travel;

// Door                     serves
// Door tables              prints the SQL of the login tables (db/001 is made from it)
// Door migrate              runs the steps of db/ that are missing; Online__Database names the user of the steps
// Door open [--journal-is-lost]   opens after a restore
if (args is ["tables"])
{
    using var m = new Tables(new DbContextOptionsBuilder<Tables>().UseNpgsql("Host=nowhere").Options);
    Console.Write(m.Database.GenerateCreateScript().Replace("\r", "")); return 0;
}
if (args is ["migrate"]) return Online.Migrate.Command(Environment.GetEnvironmentVariable("Online__Database"));

KeyFolder keys = null!;
if (Web.Begin<DoorSettings>((_, x) => { keys = new KeyFolder(x.Keys); if (x.SweepSeconds < 1) throw new InvalidOperationException("SweepSeconds is less than one"); if (x.RootKeys is not [var r1, var r2] || r1 == r2 || Paper.PublicKey(r1) == null || Paper.PublicKey(r2) == null) throw new InvalidOperationException("Roots are not two open keys on P-256"); if (x.Till != "") KeyFile.Read(x.Keys, "till.key"); if (x.Till.Split(',', StringSplitOptions.RemoveEmptyEntries).Any(a => !Uri.TryCreate(a, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))) throw new InvalidOperationException("Till is not a list of http addresses"); }) is not var (b, set)) return 3;
b.Common(set, "door", opening: args is ["open", ..]);
var s = b.Services;
s.AddSingleton(set).AddSingleton(keys).AddSingleton(new TillLine(set, keys));
s.AddDbContextPool<Tables>((p, o) => o.UseNpgsql(p.GetRequiredService<NpgsqlDataSource>()));
s.AddSingleton<Accounts>().AddSingleton<Signers>().AddSingleton<Challenges>().AddSingleton<Places>().AddSingleton<Bulk>().AddSingleton<Passes>().AddSingleton<Cases>().AddSingleton<Trips>().AddSingleton<Codes>().AddSingleton<Forgetting>().AddSingleton<Opening>().AddSingleton<IReplay, Restore>();
s.AddSingleton<ITicketOpener>(set.Real ? new NoTickets() : new StandInTickets(keys.Store));
s.AddHostedService<Rounds>().AddHostedService<TripRounds>().AddHostedService<SweepRounds>().AddHostedService<Visits>().AddHostedService<Changes>().AddAuthentication();
Sessions.Add(s, set, keys); Requests.Limits(s, set);
if (set.BehindProxy) s.Configure<ForwardedHeadersOptions>(o => { o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto; o.ForwardLimit = 1; if (set.Proxy != "") o.KnownProxies.Add(IPAddress.Parse(set.Proxy)); });

var app = b.Build();
if (args is ["open", ..])
{
    var said = await app.Services.GetRequiredService<Opening>().Open(args.Contains("--journal-is-lost"));
    Console.WriteLine(said); return said.StartsWith("open") ? 0 : 4;
}
if (set.Port == 0 || set.StaffPort == 0) return Web.Refused("Port or StaffPort is not set");
if (set.BehindProxy) app.UseForwardedHeaders();
app.Use((h, n) => Web.Outer(h, n));
app.UseRouting(); app.UseRateLimiter();
app.Use((h, n) => Sessions.Around(h, n));
app.UseAuthentication();
Requests.Map(app, set);
await Web.Serve(app, set);
return 0;

/// <summary>What every copy does again and again: list, keys. All of it can be thrown away and done anew.</summary>
sealed class Rounds(Work work, Places places, Signers signers, Forgetting forgetting, Gate gate, TimeProvider clock, ILogger<Rounds> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var said = "";
        while (!stop.IsCancellationRequested)
        {
            // each by itself: whoever may go today does not wait for a list that cannot be signed
            await Try(async () => { for (var i = 0; i < 100 && gate.Open && await work.In(async t => { await gate.Same(t); await t.OneClock(((Clock)clock).Ahead); return await forgetting.Due(t); }, stop: stop); i++) { } });
            await Try(async () =>
            {
                if (gate.Open) { signers.Load(); await work.In(async t => { await t.OneClock(((Clock)clock).Ahead); await places.MakeList(t); return 0; }, stop: stop); }
            });
            await Try(async () => { if (gate.Open) await Ended(); });
            try { await Task.Delay(gate.Open && signers.Ready ? Places.ListSeconds * 1000 : 200, stop); } catch (OperationCanceledException) { return; }
        }
        // END-4: the word is told only when the last permission really was the one it names
        async Task Ended()
        {
            if (signers.Word is not { } word) { signers.Told = null; return; }
            var (last, entry) = await work.In(async t => { await gate.Same(t); return (await Trips.Ended(t, word.Last), t.Entry); }, stop: stop);
            signers.Told = last == word.Last && (signers.Told != null && entry == null || await gate.Push(entry)) ? word.Texts : null;
            var say = last == word.Last ? "" : $"ended.jws names {word.Last:u} as the end of the permissions, but {(last is { } l ? $"that was {l:u}" : "staff have not ended them")}: not told"; if (say != said && say != "") log.LogWarning("{What}", say); said = say;
        }
        async Task Try(Func<Task> what)
        {
            try { await what(); }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException or Refuse) { log.LogWarning("round: {Why}", e.Message); }
        }
    }
}

/// <summary>Removes what is over, beside everything else: the list does not wait for it (DOOR-12).</summary>
sealed class SweepRounds(Work work, Accounts accounts, Gate gate, DoorSettings set, ILogger<SweepRounds> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        for (var pause = set.SweepSeconds / 10.0; ; pause = set.SweepSeconds)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(pause), stop); } catch (OperationCanceledException) { return; }
            try { if (gate.Open) await accounts.Sweep(work, gate, stop); }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or Refuse) { log.LogWarning("sweep: {Why}", e.Message); }
        }
    }
}
