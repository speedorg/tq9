using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using OpenIddict.Validation.AspNetCore;
using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Deletion;
using Online.Door;
using Online.Pass;
using Online.Shell;
using static Online.Shell.Web;

namespace Online.Front;

/// <summary>Who may send a request. Every request carries one; the start fails if one does not (section 4 of SPEC.md).</summary>
public enum Who { Anybody, Player, Server, Staff }
public sealed record May(Who Who, string Path);

/// <summary>All requests, in one place. The helpers open the transaction and check who asks, so no act can forget it.</summary>
public static class Requests
{
    static async Task<Caller> Token(HttpContext h) =>
        Sessions.Read((await h.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)).Principal ?? new()) ?? throw new Refuse(Refusals.SessionOver, 401);

    static void Player<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Tx, Caller, TAsk, Task<TAnswer>> act, bool alone = false, bool journal = false, bool often = true)
    {
        var r = app.MapPost(path, async (HttpContext h) =>
        {
            var me = await Token(h); var ask = typeof(TAsk) == typeof(Yes) ? (TAsk)(object)new Yes() : await Body<TAsk>(h);
            async Task<TAnswer> Do(Tx t) { await h.Of<Accounts>().Hold(t, me, alone); return await act(h, t, me, ask); }
            return Say(journal ? await Safely(h, Do) : await Act(h, Do));
        }).WithMetadata(new May(Who.Player, path));
        if (!often) r.RequireRateLimiting("login");                // what writes a lasting line at each call
    }

    /// <summary>The key is looked at before and after: what was read or written while the owner changed it does not count (COMM-3).</summary>
    internal static async Task<T> Known<T>(HttpContext h, Tx t, Func<Guid, Task<T>> act)
    {
        var r = await act(await h.Of<Places>().Server(t, h.Request.Headers.Authorization)); await h.Of<Places>().Server(t, h.Request.Headers.Authorization); return r;
    }
    static void Server<TAnswer>(this WebApplication app, string verb, string path, Func<HttpContext, Tx, Guid, Task<TAnswer>> act) =>
        app.MapMethods(path, [verb], async (HttpContext h) => { return Say(await Act(h, t => Known(h, t, id => act(h, t, id)))); })
            .WithMetadata(new May(Who.Server, path));

    static void Staff<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Tx, TAsk, Task<TAnswer>> act) =>
        app.MapPost(path, async (HttpContext h) => { CheckStaff(h); var ask = await Body<TAsk>(h); return Say(await Safely(h, t => act(h, t, ask))); }).WithMetadata(new May(Who.Staff, path));

    static bool Signed(string? by) => by is { Length: > 0 and <= 40 };

    internal static void CheckStaff(HttpContext h) => Inside(h, h.Of<Settings>().StaffPort, "Staff", h.Of<KeyFolder>().Staff);

    public static void Map(WebApplication app, DoorSettings set)
    {
        const string limited = "login";
        app.MapPost("/v1/challenge", (Challenges c, TimeProvider clock) => Say(c.Make(clock.GetUtcNow()))).RequireRateLimiting(limited).WithMetadata(new May(Who.Anybody, "/v1/challenge"));
        app.MapPost(Sessions.Path, Sessions.Token).RequireRateLimiting(limited).WithMetadata(new May(Who.Anybody, Sessions.Path));
        app.MapGet("/v1/servers", (Places p) => Results.Bytes(p.List, "application/json")).WithMetadata(new May(Who.Anybody, "/v1/servers"));
        app.MapGet("/v1/keys", (Passes p) => Say(new KeysAnswer(set.World, p.Keys))).WithMetadata(new May(Who.Anybody, "/v1/keys"));
        app.MapGet("/v1/well", (Gate g) => Say(new WellAnswer(g.Open, g.Life, set.Copy))).WithMetadata(new May(Who.Anybody, "/v1/well"));

        app.Player<Yes, MeAnswer>("/v1/me", (_, _, me, _) => Task.FromResult(new MeAnswer(me.Account.ToString())));
        app.Player<Yes, Yes>("/v1/logout", async (h, t, me, _) => { await h.Of<Accounts>().EndSession(t, me); return new(); });
        app.Player<Yes, Yes>("/v1/logout-all", async (h, t, me, _) => { await h.Of<Accounts>().EndAll(t, me.Account); return new(); }, alone: true);
        app.Player<RegisterAsk, RegisterAnswer>("/v1/communities/register", async (h, t, me, a) => { await h.Of<Accounts>().Buyer(t, me.Account); return await h.Of<Places>().Register(t, me, a); }, alone: true, journal: true, often: false);
        app.Player<NewKeyAsk, NewKeyAnswer>("/v1/communities/new-key", (h, t, me, a) => h.Of<Places>().NewKey(t, me, a), journal: true, often: false);
        app.Player<CommunityAsk, Yes>("/v1/communities/close", (h, t, me, a) => h.Of<Places>().Close(t, me, a), journal: true, often: false);

        app.MapPost("/v1/pass", async (HttpContext h) =>
        {
            var me = await Token(h); var ask = await Body<PassAsk>(h);
            var (person, now) = await Act(h, async t => { await h.Of<Accounts>().Hold(t, me); return (await h.Of<Passes>().Card(t, me, ask), t.Now); });
            return Say(h.Of<Passes>().Sign(ask, person, h.Of<Gate>().Life, now, h.Of<Chance>()));
        }).WithMetadata(new May(Who.Player, "/v1/pass"));

        // the one request a person without an account may send: whoever is gone already hears yes again (DEL-4)
        app.MapPost("/v1/me/delete", async (HttpContext h) =>
        {
            var me = await Token(h); using var r = new StreamReader(h.Request.Body); var text = await r.ReadToEndAsync(h.RequestAborted);
            DeleteAsk ask; try { ask = text == "" ? new() : JsonSerializer.Deserialize(text, Json.Default.DeleteAsk) ?? new(); } catch (JsonException) { throw new Refuse(Refusals.BadRequest); }
            // gone already: yes again (DEL-4). But whoever paid and was forgotten by a restore logs in first: he gets his account back, and only then can delete it
            var asked = await Act<DateTimeOffset?>(h, async t =>
            {
                if (await h.Of<Accounts>().Take(t, me.Account) != null) { await h.Of<Accounts>().Hold(t, me); return await h.Of<Accounts>().Clock(t); }
                return await h.Of<Accounts>().Bought(t, me.Account) ? throw new Refuse(Refusals.SessionOver, 401) : null;
            });
            if (asked is not { } then) return Say(new Yes());
            // his coins would be lost with him: he has to say that he knows (DEL-6). The till is asked while we hold nothing; an order that began meanwhile stops the deletion
            var owes = await h.Of<TillLine>().Owes(me.Account);
            if (owes && !ask.EvenCoins) throw new Refuse(Refusals.HasCoins, 409);
            return Say(await Safely(h, async t =>
            {
                if (await h.Of<Accounts>().Take(t, me.Account) == null) return new Yes();
                await h.Of<Accounts>().Hold(t, me, alone: true);
                if (await h.Of<Accounts>().Buying(t, me.Account, then)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
                await h.Of<Forgetting>().Forget(t, me.Account); return new Yes();
            }));
        }).WithMetadata(new May(Who.Player, "/v1/me/delete"));

        Purse.Map(app, Token); TripRequests.Map(app, Token);
        app.MapPost("/v1/alive", async (HttpContext h) =>
        {
            var ask = await Body<AliveAsk>(h); var from = h.Connection.RemoteIpAddress ?? IPAddress.None;
            if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
            return Say(await Act(h, t => Known(h, t, id => h.Of<Places>().Alive(t, id, ask, from.ToString()))));
        }).WithMetadata(new May(Who.Server, "/v1/alive"));
        app.Server("GET", "/v1/news", async (h, t, id) =>
        {
            var (items, next) = await h.Of<Places>().News(t, id, h.Request.Query["after"].FirstOrDefault());
            return new NewsAnswer(items, next, h.Of<Gate>().Life, t.Now, h.Of<Passes>().Keys);
        });

        app.Staff<BanAsk, Yes>("/staff/ban", (h, t, a) => h.Of<Cases>().Ban(t, a));
        app.Staff<UnbanAsk, Yes>("/staff/unban", (h, t, a) => h.Of<Cases>().Free(t, a));
        app.Staff<StaffAsk, Yes>("/staff/delete", async (h, t, a) =>
        {
            if (!Guid.TryParse(a.Account, out var id)) throw new Refuse(Refusals.BadRequest);
            if (!Signed(a.By)) throw new Refuse(Refusals.BadRequest);
            // "yes" only if he is gone now: a wrong number must not look like a deletion
            if (!await h.Of<Forgetting>().Forget(t, id, close: true, by: a.By) && !await h.Of<Forgetting>().Rest(t, id, a.By) && !await h.Of<Accounts>().Deleted(t, id)) throw new Refuse(Refusals.NoSuchAccount, 404);
            return new();
        });
        app.Staff<WithdrawAsk, Yes>("/staff/withdraw-key", (h, t, a) => Signed(a.By) ? h.Of<Passes>().Withdraw(t, a.Kid, a.By) : throw new Refuse(Refusals.BadRequest));
        if (!set.Real)
            app.MapPost("/staff/clock", (HttpContext h, int seconds) => { CheckStaff(h); ((Clock)h.Of<TimeProvider>()).Move(TimeSpan.FromSeconds(seconds)); return Say(new Yes()); }).WithMetadata(new May(Who.Staff, "/staff/clock"));
        app.MapGet("/staff/requests", (HttpContext h, EndpointDataSource all) => { CheckStaff(h); return all.Endpoints.Select(e => e.Metadata.GetMetadata<May>()).Select(m => m!.Who + " " + m.Path).Distinct().Order(); })
            .WithMetadata(new May(Who.Staff, "/staff/requests"));

        foreach (var e in ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints))
            if (e.Metadata.GetMetadata<May>() == null) throw new InvalidOperationException($"nobody said who may send {e.DisplayName}");
    }

    public static void Limits(IServiceCollection s, DoorSettings set) => s.AddRateLimiter(o =>
    {
        // per copy of the program: rough on purpose. What costs money or counts for ever is counted in the database (COMM-1)
        o.AddPolicy("login", h => RateLimitPartition.GetFixedWindowLimiter(Whose(h.Connection.RemoteIpAddress), _ => new() { PermitLimit = set.PerMinute, Window = TimeSpan.FromMinutes(1) }));
        // a community asks for work every second at most, so ten times that is enough; what it asks may be written for ever
        o.AddPolicy("trips", h => RateLimitPartition.GetFixedWindowLimiter(ByWhom(h), _ => new() { PermitLimit = set.TripsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        o.OnRejected = async (c, _) => await Refused(c.HttpContext, new Refuse(Refusals.SlowDown, 429) { RetryAfter = c.Lease.TryGetMetadata(MetadataName.RetryAfter, out var r) ? (int)r.TotalSeconds + 1 : 60 });
    });
    /// <summary>The community it says it is, from the address it calls from: nobody uses up the turn of another one.</summary>
    static string ByWhom(HttpContext h) => Whose(h.Connection.RemoteIpAddress) + (h.Request.Headers.Authorization.ToString().Split(' ', '.') is [_, var id, ..] && Guid.TryParse(id, out var g) ? g.ToString() : "");
    /// <summary>A whole IPv6 block counts as one address.</summary>
    static string Whose(IPAddress? a)
    {
        if (a == null) return "";
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        return a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? Convert.ToHexString(a.GetAddressBytes().AsSpan(0, 8)) : a.ToString();
    }
}
