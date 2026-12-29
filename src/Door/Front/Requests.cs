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
using Online.Seats;
using Online.Shell;
using Online.Travel;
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

    static void Player<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Tx, Caller, TAsk, Task<TAnswer>> act, bool alone = false, bool journal = false, bool often = true, bool settling = false)
    {
        var r = app.MapPost(path, async (HttpContext h) =>
        {
            var me = await Token(h); var ask = typeof(TAsk) == typeof(Yes) ? (TAsk)(object)new Yes() : await Body<TAsk>(h);
            async Task<TAnswer> Do(Tx t) { await h.Of<Accounts>().Hold(t, me, alone, settling); return await act(h, t, me, ask); }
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
        app.MapGet("/v1/servers", (Places p) => Say(p.List)).WithMetadata(new May(Who.Anybody, "/v1/servers"));
        app.MapGet("/v1/keys", (Signers s) => Say(new KeysAnswer(set.World, s.Keys, s.Told))).WithMetadata(new May(Who.Anybody, "/v1/keys"));
        app.MapGet("/v1/well", (Gate g) => Say(new WellAnswer(g.Open, g.Life, set.Copy))).WithMetadata(new May(Who.Anybody, "/v1/well"));
        foreach (var (path, r) in Ready.Map(app)) r.WithMetadata(new May(Who.Anybody, path));

        app.Player<Yes, MeAnswer>("/v1/me", (_, _, me, _) => Task.FromResult(new MeAnswer(me.Account.ToString())), settling: true);
        app.Player<StayAsk, Yes>("/v1/me/stay", async (h, t, me, a) => { await h.Of<Forgetting>().Stay(t, me.Account, a.Number); return new(); }, alone: true, journal: true, often: false, settling: true);
        app.Player<Yes, Yes>("/v1/logout", async (h, t, me, _) => { await h.Of<Accounts>().EndSession(t, me); return new(); }, settling: true);
        app.Player<Yes, Yes>("/v1/logout-all", async (h, t, me, _) => { await h.Of<Accounts>().EndAll(t, me.Account); return new(); }, alone: true, settling: true);
        app.Player<RegisterAsk, RegisterAnswer>("/v1/communities/register", async (h, t, me, a) => { await h.Of<Accounts>().Buyer(t, me.Account); return await h.Of<Places>().Register(t, me, a); }, alone: true, journal: true, often: false);
        app.Player<NewKeyAsk, NewKeyAnswer>("/v1/communities/new-key", (h, t, me, a) => h.Of<Places>().NewKey(t, me, a), journal: true, often: false);
        app.Player<CommunityAsk, Yes>("/v1/communities/close", (h, t, me, a) => h.Of<Places>().Close(t, me, a), journal: true, often: false);

        app.MapPost("/v1/pass", async (HttpContext h) =>
        {
            var me = await Token(h); var ask = await Body<PassAsk>(h);
            var (person, city, now) = await Act(h, async t => { await h.Of<Accounts>().Hold(t, me); var c = await h.Of<Passes>().Card(t, me, ask); if (!h.Of<Signers>().Can(Kinds.Pass)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 }; if (set.VisitCoins > 0 && set.Till != "") await h.Of<Accounts>().Visited(t, me.Account, set.VisitCoins); return (c.Person, c.City, t.Now); });
            return Say(h.Of<Passes>().Sign(ask, person, city, h.Of<Gate>().Life, now, h.Of<Chance>()));
        }).WithMetadata(new May(Who.Player, "/v1/pass"));

        app.Player<PlayingAsk, PlayingAnswer>("/v1/playing", (h, t, me, a) => h.Of<Passes>().Playing(t, me, a));
        app.Player<SeatCodeAsk, SeatCodeAnswer>("/v1/seat/code", (h, t, me, a) => h.Of<Codes>().Show(t, me, a), alone: true, often: false);
        Seat<SeatLookAnswer>("/v1/seat/look", (c, t, me, a) => c.Look(t, me, a)); Seat<Yes>("/v1/seat/confirm", (c, t, me, a) => c.Confirm(t, me, a));
        void Seat<T>(string path, Func<Codes, Tx, Caller, SeatAsk, Task<(T?, Refuse?)>> act) where T : class => app.MapPost(path, async (HttpContext h) =>
        {
            var me = await Token(h); var ask = await Body<SeatAsk>(h);
            // the wrong code is written down before he hears no
            var (yes, no) = await Safely(h, async t => { await h.Of<Accounts>().Hold(t, me, alone: true); return await act(h.Of<Codes>(), t, me, ask); }); return no == null ? Say(yes!) : throw no;
        }).WithMetadata(new May(Who.Player, path));
        app.MapPost("/v1/seat/pass", async (HttpContext h) =>
        {
            var me = await Token(h); var ask = await Body<SeatPassAsk>(h);
            var (sign, entry) = await Act(h, async t => { await h.Of<Accounts>().Hold(t, me); return await h.Of<Codes>().Fetch(t, me, ask); }); if (sign == null) return Say(new SeatPassAnswer(null));
            return await h.Of<Gate>().Push(entry) ? Say(sign()) : throw new Refuse(Refusals.JournalAway, 503) { RetryAfter = 5 };
        }).WithMetadata(new May(Who.Player, "/v1/seat/pass"));

        // no account needed: the number is his key, nobody can guess it, and he may have no account any more (DEL-9)
        app.MapGet("/v1/deletion", async (HttpContext h) =>
        {
            if (!long.TryParse(h.Request.Query["number"].FirstOrDefault(), out var number) || !Guid.TryParse(h.Request.Query["community"].FirstOrDefault(), out var community)) throw new Refuse(Refusals.BadRequest);
            var body = await Act(h, t => h.Of<Places>().LastWord(t, community, number, set.World));
            var (keys, text) = h.Of<Signers>().Both(Kinds.Deletion, JsonSerializer.SerializeToUtf8Bytes(body, Json.Default.DeletionBody)); return Say(new DeletionAnswer(keys, text));
        }).RequireRateLimiting(limited).WithMetadata(new May(Who.Anybody, "/v1/deletion"));

        // the one request a person without an account may send: whoever is gone already hears yes again (DEL-4)
        app.MapPost("/v1/me/delete", async (HttpContext h) =>
        {
            var me = await Token(h); var ask = await Body<DeleteAsk>(h); if (!Guid.TryParse(ask.Request, out var request)) throw new Refuse(Refusals.BadRequest);
            // gone already: yes again (DEL-4). But whoever paid and was forgotten by a restore logs in first: he gets his account back, and only then can delete it
            var (asked, had) = await Safely<(DateTimeOffset?, DeleteAnswer)>(h, async t =>
            {
                var none = new DeleteAnswer(null, null);
                if (await h.Of<Accounts>().Take(t, me.Account) == null) return await h.Of<Accounts>().Bought(t, me.Account) ? throw new Refuse(Refusals.SessionOver, 401) : (null, none);
                await h.Of<Accounts>().Hold(t, me, settling: true);
                return await h.Of<Forgetting>().Asked(t, me.Account, request) is { } d ? (null, d) : (await h.Of<Accounts>().Clock(t), none);
            });
            if (asked is not { } then) return Say(had);
            // his coins would be lost with him: he has to say that he knows (DEL-6). The till is asked while we hold nothing; an order that began meanwhile stops the deletion
            var owes = await h.Of<TillLine>().Owes(me.Account);
            if (owes && !ask.EvenCoins) throw new Refuse(Refusals.HasCoins, 409);
            return Say(await Safely(h, async t =>
            {
                if (await h.Of<Accounts>().Take(t, me.Account) == null) return new DeleteAnswer(null, null);
                await h.Of<Accounts>().Hold(t, me, alone: true, settling: true); if (await h.Of<Forgetting>().Asked(t, me.Account, request) is { } d) return d;
                // "there is no till" is only believed where nobody ever used one: else a setting is wrong, and nobody can say what he has
                if (!h.Of<TillLine>().There && await h.Of<Accounts>().TillUsed(t)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 60 };
                // whoever has said that his coins may go need not wait for those of today
                if (!ask.EvenCoins && h.Of<TillLine>().There && await h.Of<Accounts>().Finding(t, me.Account, then)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
                if (await h.Of<Accounts>().Buying(t, me.Account, then)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
                return await h.Of<Forgetting>().Lock(t, me.Account, request);
            }));
        }).RequireRateLimiting(limited).WithMetadata(new May(Who.Player, "/v1/me/delete"));

        Purse.Map(app, Token); TripRequests.Map(app, Token);
        app.MapPost("/v1/alive", async (HttpContext h) =>
        {
            var ask = await Body<AliveAsk>(h); var from = h.Connection.RemoteIpAddress ?? IPAddress.None;
            var (said, trips) = await Act(h, async t => { await TripRequests.Time(h, t); return await Known(h, t, async id => (await h.Of<Places>().Alive(t, id, ask, from), await Trips.Works(t))); }); var s = h.Of<Signers>();
            return Say(said with { Passes = s.Can(Kinds.Pass), Orders = s.Can(Kinds.Orders), Trips = trips, Ended = s.Told != null });
        }).WithMetadata(new May(Who.Server, "/v1/alive"));
        app.Server("GET", "/v1/news", async (h, t, id) =>
        {
            if (h.Request.Query["ask"].Count > 0) await h.Of<Places>().Knows(t, id, h.Request.Query["knows"].FirstOrDefault()?.Split(',').Contains(NewsKinds.LooksChanged) == true);
            var news = await h.Of<Places>().News(t, id, h.Request.Query["after"].FirstOrDefault(), h.Request.Query["ask"].FirstOrDefault(), set.World, h.Of<Gate>().Life); var signers = h.Of<Signers>();
            var (keys, orders) = signers.Both(Kinds.Orders, JsonSerializer.SerializeToUtf8Bytes(news, Json.Default.OrdersBody)); return new NewsAnswer(keys, orders);
        });

        app.Staff<BanAsk, Yes>("/staff/ban", (h, t, a) => h.Of<Cases>().Ban(t, a));
        app.Staff<BulkAsk, Yes>("/staff/bulk", (h, t, a) => h.Of<Bulk>().Send(t, a));
        app.Staff<PlaceAsk, Yes>("/staff/place", (h, t, a) => h.Of<Bulk>().Place(t, a));
        app.Staff<UnbanAsk, Yes>("/staff/unban", (h, t, a) => h.Of<Cases>().Free(t, a));
        app.Staff<StaffStayAsk, Yes>("/staff/stay", async (h, t, a) =>
        {
            if (!Guid.TryParse(a.Account, out var id) || !Signed(a.By)) throw new Refuse(Refusals.BadRequest);
            await h.Of<Forgetting>().Stay(t, id, a.Number, a.By); return new();
        });
        app.Staff<StaffAsk, Yes>("/staff/delete", async (h, t, a) =>
        {
            if (!Guid.TryParse(a.Account, out var id)) throw new Refuse(Refusals.BadRequest);
            if (!Signed(a.By)) throw new Refuse(Refusals.BadRequest);
            // "yes" only if he is gone now: a wrong number must not look like a deletion
            if (!await h.Of<Forgetting>().Forget(t, id, close: true, by: a.By) && !await h.Of<Forgetting>().Rest(t, id, a.By) && !await h.Of<Accounts>().Deleted(t, id)) throw new Refuse(Refusals.NoSuchAccount, 404);
            return new();
        });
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
