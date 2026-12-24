using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Npgsql;
using OpenIddict.Validation.AspNetCore;
using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Deletion;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Front;

/// <summary>Who may send a request. Every request carries one; the start fails if one does not (section 4 of SPEC.md).</summary>
public enum Who { Anybody, Player, Server, Staff }
public sealed record May(Who Who, string Path);

/// <summary>All requests, in one place. The helpers open the transaction and check who asks, so no act can forget it.</summary>
public static class Requests
{
    static async Task<T> Body<T>(HttpContext h)
    {
        try { return await h.Request.ReadFromJsonAsync(typeof(T), Json.Default, h.RequestAborted) is T b ? b : throw new Refuse(Refusals.BadRequest); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or BadHttpRequestException) { throw new Refuse(Refusals.BadRequest); }
    }
    static IResult Say<T>(T answer) => Results.Json(answer, typeof(T), Json.Default);
    static T Of<T>(HttpContext h) where T : notnull => h.RequestServices.GetRequiredService<T>();

    static async Task<Caller> Token(HttpContext h) =>
        Sessions.Read((await h.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)).Principal ?? new()) ?? throw new Refuse(Refusals.SessionOver, 401);

    /// <summary>One transaction, in the database we know: not in an old copy that took its place while the question was on its way.</summary>
    static Task<T> Act<T>(HttpContext h, Func<Tx, Task<T>> act) => Of<Work>(h).In(async t => { await Of<Gate>(h).Same(t); return await act(t); });

    /// <summary>If the act wrote to the journal, "yes" waits until the file has it (SHELL-2).</summary>
    static async Task<T> Safely<T>(HttpContext h, Func<Tx, Task<T>> act)
    {
        Guid? mine = null;
        var r = await Act(h, async t => { var x = await act(t); mine = t.Entry; return x; });
        return await Of<Gate>(h).Push(mine) ? r : throw new Refuse(Refusals.JournalAway, 503) { RetryAfter = 5 };
    }

    static void Player<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Tx, Caller, TAsk, Task<TAnswer>> act, bool alone = false, bool journal = false, bool often = true)
    {
        var r = app.MapPost(path, async (HttpContext h) =>
        {
            var me = await Token(h); var ask = typeof(TAsk) == typeof(Yes) ? (TAsk)(object)new Yes() : await Body<TAsk>(h);
            async Task<TAnswer> Do(Tx t) { await Of<Accounts>(h).Hold(t, me, alone); return await act(h, t, me, ask); }
            return Say(journal ? await Safely(h, Do) : await Act(h, Do));
        }).WithMetadata(new May(Who.Player, path));
        if (!often) r.RequireRateLimiting("login");                // what writes a lasting line at each call
    }

    /// <summary>The key is looked at before and after: what was read or written while the owner changed it does not count (COMM-3).</summary>
    static async Task<T> Known<T>(HttpContext h, Tx t, Func<Guid, Task<T>> act)
    {
        var r = await act(await Of<Places>(h).Server(t, h.Request.Headers.Authorization)); await Of<Places>(h).Server(t, h.Request.Headers.Authorization); return r;
    }
    static void Server<TAnswer>(this WebApplication app, string verb, string path, Func<HttpContext, Tx, Guid, Task<TAnswer>> act) =>
        app.MapMethods(path, [verb], async (HttpContext h) => { return Say(await Act(h, t => Known(h, t, id => act(h, t, id)))); })
            .WithMetadata(new May(Who.Server, path));

    static void Staff<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Tx, TAsk, Task<TAnswer>> act) =>
        app.MapPost(path, async (HttpContext h) => { CheckStaff(h); var ask = await Body<TAsk>(h); return Say(await Safely(h, t => act(h, t, ask))); }).WithMetadata(new May(Who.Staff, path));

    static bool Signed(string? by) => by is { Length: > 0 and <= 40 };

    /// <summary>BAN-3: the inner port and the staff key. From outside these requests do not even exist.</summary>
    static void CheckStaff(HttpContext h)
    {
        if (h.Connection.LocalPort != Of<Settings>(h).StaffPort) throw new Refuse(Refusals.BadRequest, 404);
        byte[] shown;
        try { shown = Convert.FromHexString(h.Request.Headers.Authorization.ToString().Replace("Staff ", "")); } catch (FormatException) { shown = []; }
        if (!CryptographicOperations.FixedTimeEquals(shown, Of<KeyFolder>(h).Staff)) throw new Refuse(Refusals.BadKey, 401);
    }

    public static void Map(WebApplication app, Settings set)
    {
        const string limited = "login";
        app.MapPost("/v1/challenge", (Challenges c, TimeProvider clock) => Say(c.Make(clock.GetUtcNow()))).RequireRateLimiting(limited).WithMetadata(new May(Who.Anybody, "/v1/challenge"));
        app.MapPost(Sessions.Path, Sessions.Token).RequireRateLimiting(limited).WithMetadata(new May(Who.Anybody, Sessions.Path));
        app.MapGet("/v1/servers", (Places p) => Results.Bytes(p.List, "application/json")).WithMetadata(new May(Who.Anybody, "/v1/servers"));
        app.MapGet("/v1/keys", (Passes p) => Say(new KeysAnswer(set.World, p.Keys))).WithMetadata(new May(Who.Anybody, "/v1/keys"));
        app.MapGet("/v1/well", (Gate g) => Say(new WellAnswer(g.Open, g.Life, set.Copy))).WithMetadata(new May(Who.Anybody, "/v1/well"));

        app.Player<Yes, MeAnswer>("/v1/me", (_, _, me, _) => Task.FromResult(new MeAnswer(me.Account.ToString())));
        app.Player<Yes, Yes>("/v1/logout", async (h, t, me, _) => { await Of<Accounts>(h).EndSession(t, me); return new(); });
        app.Player<Yes, Yes>("/v1/logout-all", async (h, t, me, _) => { await Of<Accounts>(h).EndAll(t, me.Account); return new(); }, alone: true);
        app.Player<RegisterAsk, RegisterAnswer>("/v1/communities/register", (h, t, me, a) => Of<Places>(h).Register(t, me, a), alone: true, often: false);
        app.Player<NewKeyAsk, NewKeyAnswer>("/v1/communities/new-key", (h, t, me, a) => Of<Places>(h).NewKey(t, me, a), journal: true, often: false);
        app.Player<CommunityAsk, Yes>("/v1/communities/close", (h, t, me, a) => Of<Places>(h).Close(t, me, a), journal: true, often: false);

        app.MapPost("/v1/pass", async (HttpContext h) =>
        {
            var me = await Token(h); var ask = await Body<PassAsk>(h);
            var (person, now) = await Act(h, async t => { await Of<Accounts>(h).Hold(t, me); return (await Of<Passes>(h).Card(t, me, ask), t.Now); });
            return Say(Of<Passes>(h).Sign(ask, person, Of<Gate>(h).Life, now, Of<Chance>(h)));
        }).WithMetadata(new May(Who.Player, "/v1/pass"));

        // the one request a person without an account may send: whoever is gone already hears yes again (DEL-4)
        app.MapPost("/v1/me/delete", async (HttpContext h) =>
        {
            var me = await Token(h);
            return Say(await Safely(h, async t =>
            {
                if (await Of<Accounts>(h).Take(t, me.Account) == null) return new Yes();
                await Of<Accounts>(h).Hold(t, me, alone: true); await Of<Forgetting>(h).Forget(t, me.Account); return new Yes();
            }));
        }).WithMetadata(new May(Who.Player, "/v1/me/delete"));

        app.MapPost("/v1/alive", async (HttpContext h) =>
        {
            var ask = await Body<AliveAsk>(h); var from = h.Connection.RemoteIpAddress ?? IPAddress.None;
            if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
            return Say(await Act(h, t => Known(h, t, id => Of<Places>(h).Alive(t, id, ask, from.ToString()))));
        }).WithMetadata(new May(Who.Server, "/v1/alive"));
        app.Server("GET", "/v1/news", async (h, t, id) =>
        {
            var (items, next) = await Of<Places>(h).News(t, id, h.Request.Query["after"].FirstOrDefault());
            return new NewsAnswer(items, next, Of<Gate>(h).Life, t.Now, Of<Passes>(h).Keys);
        });

        app.Staff<BanAsk, Yes>("/staff/ban", (h, t, a) => Of<Cases>(h).Ban(t, a));
        app.Staff<UnbanAsk, Yes>("/staff/unban", (h, t, a) => Of<Cases>(h).Free(t, a));
        app.Staff<StaffAsk, Yes>("/staff/delete", async (h, t, a) =>
        {
            if (!Guid.TryParse(a.Account, out var id)) throw new Refuse(Refusals.BadRequest);
            if (!Signed(a.By)) throw new Refuse(Refusals.BadRequest);
            // "yes" only if he is gone now: a wrong number must not look like a deletion
            if (!await Of<Forgetting>(h).Forget(t, id, close: true, by: a.By) && !await Of<Accounts>(h).Deleted(t, id)) throw new Refuse(Refusals.NoSuchAccount, 404);
            return new();
        });
        app.Staff<WithdrawAsk, Yes>("/staff/withdraw-key", (h, t, a) => Signed(a.By) ? Of<Passes>(h).Withdraw(t, a.Kid, a.By) : throw new Refuse(Refusals.BadRequest));
        if (!set.Real)
            app.MapPost("/staff/clock", (HttpContext h, int seconds) => { CheckStaff(h); ((Clock)Of<TimeProvider>(h)).Move(TimeSpan.FromSeconds(seconds)); return Say(new Yes()); }).WithMetadata(new May(Who.Staff, "/staff/clock"));
        app.MapGet("/staff/requests", (HttpContext h, EndpointDataSource all) => { CheckStaff(h); return all.Endpoints.Select(e => e.Metadata.GetMetadata<May>()).Select(m => m!.Who + " " + m.Path).Distinct().Order(); })
            .WithMetadata(new May(Who.Staff, "/staff/requests"));

        foreach (var e in ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints))
            if (e.Metadata.GetMetadata<May>() == null) throw new InvalidOperationException($"nobody said who may send {e.DisplayName}");
    }

    /// <summary>Around everything: the trace number, the gate, and a name for every "no".</summary>
    public static async Task Outer(HttpContext h, RequestDelegate next)
    {
        if (Activity.Current is { } a) h.Response.Headers[Heads.Trace] = a.TraceId.ToHexString();
        try
        {
            var g = Of<Gate>(h); var set = Of<Settings>(h);
            if (!g.Open && h.Request.Path != "/v1/well" && h.Request.Path != "/staff/requests") throw new Refuse(Refusals.Shut, 503) { RetryAfter = 10 };
            if (h.Request.Headers[Heads.Words] is { Count: > 0 } w && int.TryParse(w, out var n) && n < set.OldestWords) throw new Refuse(Refusals.TooOld, 426);
            await next(h);
            if (h.Response is { HasStarted: false, StatusCode: 404 or 405 or 415, ContentLength: null, ContentType: null }) throw new Refuse(Refusals.BadRequest, h.Response.StatusCode);
        }
        catch (Refuse no) { await Refused(h, no); }
        catch (BadHttpRequestException e) { await Refused(h, new Refuse(Refusals.BadRequest, e.StatusCode)); }
        // a letter PostgreSQL cannot keep (the zero one) in any text
        catch (Exception e) when (Chain(e).OfType<PostgresException>().Any(p => p.SqlState is PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter)) { await Refused(h, new Refuse(Refusals.BadRequest)); }
        catch (Exception e) when (Away(e))
        {
            var why = e.GetBaseException().Message; Activity.Current?.AddEvent(new(why)); Of<ILogger<Refuse>>(h).LogWarning("try-again: {Path} {Why}", h.Request.Path, why); await Refused(h, new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 });
        }
    }
    /// <summary>The database is not there, is starting, is full, or a wait was too long. Everything else is our mistake and stays loud.</summary>
    static bool Away(Exception e) => e.GetBaseException() is TimeoutException or IOException or System.Net.Sockets.SocketException || Chain(e).OfType<NpgsqlException>().Any(n =>
        n is not PostgresException p || p.SqlState is ['5', '7' or '3' or '5' or '8', ..] or ['0', '8', ..] or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure);
    static IEnumerable<Exception> Chain(Exception? e) { for (; e != null; e = e.InnerException) yield return e; }

    static Task Refused(HttpContext h, Refuse no)
    {
        Activity.Current?.SetTag("refusal", no.Refusal);
        if (h.Response.HasStarted) return Task.CompletedTask;
        h.Response.Clear(); h.Response.StatusCode = no.Status;
        if (Activity.Current is { } a) h.Response.Headers[Heads.Trace] = a.TraceId.ToHexString();
        if (no.RetryAfter is { } s) h.Response.Headers.RetryAfter = s.ToString();
        return h.Response.WriteAsJsonAsync(no.Say(), typeof(No), Json.Default);
    }

    public static void Limits(IServiceCollection s, Settings set) => s.AddRateLimiter(o =>
    {
        // per copy of the program: rough on purpose. What costs money or counts for ever is counted in the database (COMM-1)
        o.AddPolicy("login", h => RateLimitPartition.GetFixedWindowLimiter(Whose(h.Connection.RemoteIpAddress), _ => new() { PermitLimit = set.PerMinute, Window = TimeSpan.FromMinutes(1) }));
        o.OnRejected = async (c, _) => await Refused(c.HttpContext, new Refuse(Refusals.SlowDown, 429) { RetryAfter = c.Lease.TryGetMetadata(MetadataName.RetryAfter, out var r) ? (int)r.TotalSeconds + 1 : 60 });
    });
    /// <summary>A whole IPv6 block counts as one address.</summary>
    static string Whose(IPAddress? a)
    {
        if (a == null) return "";
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        return a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? Convert.ToHexString(a.GetAddressBytes().AsSpan(0, 8)) : a.ToString();
    }
}
