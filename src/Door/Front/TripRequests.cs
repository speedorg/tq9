using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using Online.Contract;
using Online.Door;
using Online.Shell;
using Online.Travel;
using static Online.Shell.Web;

namespace Online.Front;

/// <summary>The requests about trips. Every answer waits until all that was committed before it is in the journal, also what others did: a "he is here" must not come from a line that a restore could forget.</summary>
static class TripRequests
{
    /// <summary>A community with a thousand guests names them all.</summary>
    const int MostBytes = 256 * 1024;

    internal static Task Time(HttpContext h, Tx t) => t.OneClock(((Clock)h.Of<TimeProvider>()).Ahead);
    static void City<TAsk, TAnswer>(this WebApplication app, string path, Func<Trips, Tx, Guid, TAsk, Task<TAnswer>> act) =>
        app.MapPost(path, async (HttpContext h) => { var ask = await Body<TAsk>(h); return Say(await Safely(h, async t => { await Time(h, t); return await Requests.Known(h, t, id => act(h.Of<Trips>(), t, id, ask)); })); })
            .RequireRateLimiting("trips").WithMetadata(new May(Who.Server, path), new RequestSizeLimitAttribute(MostBytes));

    public static void Map(WebApplication app, Func<HttpContext, Task<Caller>> who)
    {
        app.City<LeaveAsk, CallAnswer>("/v1/trips/leave", (x, t, me, a) => x.Leave(t, me, a));
        app.City<ReserveAsk, CallAnswer>("/v1/trips/reserve", (x, t, me, a) => x.Reserve(t, me, a));
        app.City<ReturnAsk, CallAnswer>("/v1/trips/return", (x, t, me, a) => x.Return(t, me, a));
        app.City<WorkAsk, WorkAnswer>("/v1/trips/work", (x, t, me, a) => x.Work(t, me, a));
        app.City<DoneAsk, Yes>("/v1/trips/done", (x, t, me, a) => x.Done(t, me, a));
        app.City<PermissionAsk, PermissionAnswer>("/v1/trips/permission", (x, t, me, a) => x.Permission(t, me, a));
        app.City<KnowAsk, KnowAnswer>("/v1/trips/know", (x, t, me, a) => x.Know(t, me, a));
        app.City<WordAsk, Yes>("/v1/word", (x, t, me, a) => x.Word(t, me, a));
        app.City<KnowPartAsk, KnowPart>("/v1/trips/know-part", (x, t, me, a) => x.Part(t, me, a));
        app.MapPost("/v1/trips/home", async (HttpContext h) => { var me = await who(h); var ask = await Body<CallHomeAsk>(h); return Say(await Safely(h, async t => { await Time(h, t); await h.Of<Accounts>().Hold(t, me); return await h.Of<Trips>().CallHome(t, me.Account, ask); })); })
            .WithMetadata(new May(Who.Player, "/v1/trips/home"));
        app.MapPost("/v1/trips/where", async (HttpContext h) => { var me = await who(h); return Say(await Safely(h, async t => { await Time(h, t); await h.Of<Accounts>().Hold(t, me); return await h.Of<Trips>().Where(t, me.Account); })); })
            .WithMetadata(new May(Who.Player, "/v1/trips/where"));
        app.MapPost("/staff/trips/open", async (HttpContext h) => { Requests.CheckStaff(h); return Say(await Safely(h, async t => { await Time(h, t); var s = h.Of<Signers>(); if (!s.Looked) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 }; if (s.Word is { } word) await Trips.Ended(t, word.Last); return await Trips.Reopen(t); })); }).WithMetadata(new May(Who.Staff, "/staff/trips/open"));
        // END-4: for good. The name of our world has to be written out: nobody does this by a slip
        app.MapPost("/staff/end", async (HttpContext h) => { Requests.CheckStaff(h); var ask = await Body<EndAsk>(h); if (ask.World != h.Of<Settings>().World || ask.By is not { Length: > 0 and <= 40 }) throw new Refuse(Refusals.BadRequest); return Say(await Safely(h, t => Trips.End(t, ask.By, ((Clock)h.Of<TimeProvider>()).Ahead))); }).WithMetadata(new May(Who.Staff, "/staff/end"));
    }
}

/// <summary>What every copy does for the trips every two seconds: says that we are here, watches our own clock, ends what is over.</summary>
sealed class TripRounds(Work work, Trips trips, Gate gate, TimeProvider clock, ILogger<TripRounds> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var ahead = () => ((Clock)clock).Ahead; DateTimeOffset? wall = null; var ran = clock.GetTimestamp(); var said = "";
        while (!stop.IsCancellationRequested)
        {
            var why = "";
            try
            {
                if (gate.Open)
                {
                    var (now, tick, doubt) = await work.In(async t =>
                    {
                        await gate.Same(t); await t.OneClock(ahead()); var tick = clock.GetTimestamp();
                        return (t.Now, tick, await trips.Pulse(t, wall is { } w && Math.Abs(((t.Now - w) - clock.GetElapsedTime(ran, tick)).TotalSeconds) > 5));
                    }, stop: stop);
                    if (doubt) log.LogWarning("trips: our time was in doubt, every permission counts as given now");
                    (wall, ran) = (now, tick);                       // only when it is done: a jump seen once is not forgotten by a failed round
                    while (!await work.In(async t => { await gate.Same(t); await t.OneClock(ahead()); return await trips.Round(t); }, stop: stop)) { }
                }
            }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or Refuse) { why = e.Message; }
            if (why != said) { said = why; log.LogWarning("trips: {Why}", why == "" ? "going again" : why); }
            try { await Task.Delay(gate.Open ? 2000 : 200, stop); } catch (OperationCanceledException) { return; }
        }
    }
}
