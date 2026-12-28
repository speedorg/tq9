using System.Data.Common;
using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using Online.Contract;
using Online.Shell;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Online.Door;

/// <summary>Log in and refresh. OpenIddict makes, stores, turns over and ends the tokens; ours is: which account, may it, and the transaction around it.</summary>
public static class Sessions
{
    public const string StampClaim = "stamp", Path = "/v1/token";
    public static readonly TimeSpan Way = TimeSpan.FromMinutes(15), Whole = TimeSpan.FromDays(30), Grace = TimeSpan.FromSeconds(60);

    public static void Add(IServiceCollection s, DoorSettings set, KeyFolder keys)
    {
        s.AddIdentityCore<Account>().AddEntityFrameworkStores<Tables>();
        s.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<Tables>())
            .AddServer(o =>
            {
                o.SetTokenEndpointUris(Path).AcceptAnonymousClients();
                o.AllowCustomFlow(Grants.Ticket).AllowRefreshTokenFlow();
                if (!set.Real) o.AllowCustomFlow(Grants.Test);
                o.UseReferenceRefreshTokens().DisableSlidingRefreshTokenExpiration().DisableAccessTokenEncryption();
                o.SetAccessTokenLifetime(Way).SetRefreshTokenLifetime(Whole).SetRefreshTokenReuseLeeway(Grace);
                o.SetIssuer(new Uri("https://" + set.World + ".invalid/"));
                o.AddSigningKey(new ECDsaSecurityKey(keys.Token) { KeyId = "token" }).AddEncryptionKey(new SymmetricSecurityKey(keys.Seal));
                var web = o.UseAspNetCore().EnableTokenEndpointPassthrough();
                if (!set.Real) web.DisableTransportSecurityRequirement();
                // every use asks our own row (DOOR-6), so the short token needs no row of its own
                o.AddEventHandler<OpenIddictServerEvents.GenerateTokenContext>(b => b.SetOrder(int.MinValue + 100_000).UseInlineHandler(c =>
                {
                    if (c.TokenType == TokenTypeIdentifiers.AccessToken) c.CreateTokenEntry = false;
                    return default;
                }));
                o.AddEventHandler<OpenIddictServerEvents.ApplyTokenResponseContext>(b => b.SetOrder(int.MinValue + 100_000).UseInlineHandler(Finish));
            })
            .AddValidation(o => { o.UseLocalServer(); o.UseAspNetCore(); });
    }

    /// <summary>Commit first, answer second (SHELL-1); and give every "no" of the library one of our names (SHELL-12).</summary>
    static async ValueTask Finish(OpenIddictServerEvents.ApplyTokenResponseContext c)
    {
        var http = c.Transaction.GetHttpRequest()!.HttpContext;
        if (http.Items[typeof(IDbContextTransaction)] is IDbContextTransaction t)
        {
            if (http.Items[typeof(Refuse)] != null) await t.RollbackAsync();
            else using (Work.Trace.StartActivity("commit")) await t.CommitAsync();
        }
        if (c.Error == null) return;
        var no = http.Items[typeof(Refuse)] as Refuse
            ?? new Refuse(c.Error is Errors.InvalidGrant or Errors.InvalidToken && c.Request?.IsRefreshTokenGrantType() == true ? Refusals.SessionOver : Refusals.BadRequest);
        c.Response["refusal"] = no.Refusal;
        if (no.Case != null) c.Response["case"] = no.Case;
        if (no.Until is { } u) c.Response["until"] = u.ToString("O");
    }

    /// <summary>One transaction around all that OpenIddict does for this request.</summary>
    public static async Task Around(HttpContext http, RequestDelegate next)
    {
        if (http.Request.Path.StartsWithSegments(Path, out var more) && more.HasValue) throw new Refuse(Refusals.BadRequest, 404);
        if (http.Request.Path != Path || !HttpMethods.IsPost(http.Request.Method) || !http.Request.HasFormContentType) { await next(http); return; }
        IFormCollection form;
        try { form = await http.Request.ReadFormAsync(http.RequestAborted); } catch (InvalidDataException) { throw new Refuse(Refusals.BadRequest); }      // first the whole question, then a connection: a slow sender holds none
        var db = http.RequestServices.GetRequiredService<Tables>();
        await using var t = await db.Database.BeginTransactionAsync();
        http.Items[typeof(IDbContextTransaction)] = t;
        await http.RequestServices.GetRequiredService<Gate>().Same(new Tx((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)t.GetDbTransaction(),
            http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(), http.RequestServices.GetRequiredService<Chance>(), http.RequestServices.GetRequiredService<DoorSettings>().Books));
        if (form["grant_type"] == Grants.Refresh && form["refresh_token"].ToString() is { Length: > 0 and < 4096 } token) await AskedAgain(http, db, token);
        await next(http);
    }

    /// <summary>DOOR-5: the second use of a token within the grace takes back what the first one got; showing something taken back ends the session.</summary>
    static async Task AskedAgain(HttpContext http, Tables db, string token)
    {
        var tokens = http.RequestServices.GetRequiredService<IOpenIddictTokenManager>();
        if (await tokens.FindByReferenceIdAsync(token) is not { } mine || await tokens.GetAuthorizationIdAsync(mine) is not { } session) return;
        // one at a time per session; the row is read again behind the lock
        await db.Database.ExecuteSqlAsync($"""select 1 from door."OpenIddictAuthorizations" where "Id" = {session} for update""");
        await db.Entry(mine).ReloadAsync();
        if (await tokens.HasStatusAsync(mine, Statuses.Revoked))
        {
            var all = http.RequestServices.GetRequiredService<IOpenIddictAuthorizationManager>();
            if (await all.FindByIdAsync(session) is { } a) { await db.Entry(a).ReloadAsync(); await all.TryRevokeAsync(a); }
            return;
        }
        if (!await tokens.HasStatusAsync(mine, Statuses.Redeemed)) return;
        await foreach (var other in tokens.FindByAuthorizationIdAsync(session))
            if (!ReferenceEquals(other, mine) && !await tokens.HasStatusAsync(other, Statuses.Revoked)) await tokens.TryRevokeAsync(other);      // also one that was used meanwhile
    }

    /// <summary>POST /v1/token, after OpenIddict has checked the form and, for a refresh, the token.</summary>
    public static async Task<IResult> Token(HttpContext http, Tables db, UserManager<Account> users, Accounts accounts, Challenges challenges,
        ITicketOpener opener, DoorSettings set, TimeProvider clock, Chance chance)
    {
        var ask = http.GetOpenIddictServerRequest()!;
        var c = db.Database.GetDbConnection(); var t = db.Database.CurrentTransaction!.GetDbTransaction();
        var tx = new Tx((NpgsqlConnection)c, (NpgsqlTransaction)t, clock.GetUtcNow(), chance, set.Books);
        try
        {
            Caller who;
            if (ask.IsRefreshTokenGrantType())
            {
                var old = (await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)).Principal!;
                who = Read(old) ?? throw new Refuse(Refusals.SessionOver);
                await accounts.Hold(tx, who, settling: true);
            }
            else
            {
                var (provider, login) = ask.GrantType == Grants.Ticket ? ("store", await Store(tx, ask, challenges, opener, set))
                    : !set.Real && ask.GrantType == Grants.Test && (string?)ask["name"] is { Length: > 0 and <= 64 } n ? ("test", n) : throw new Refuse(Refusals.BadRequest);
                who = await Enter(tx, db, users, accounts, provider, login);
            }
            var id = new ClaimsIdentity("token", Claims.Subject, Claims.Role);
            id.SetClaim(Claims.Subject, who.Account.ToString()).SetClaim(StampClaim, who.Stamp).SetScopes(Scopes.OfflineAccess);
            id.SetDestinations(_ => [Destinations.AccessToken]);
            return Results.SignIn(new ClaimsPrincipal(id), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }
        catch (Refuse no)
        {
            http.Items[typeof(Refuse)] = no;
            return Results.Forbid(new AuthenticationProperties(new Dictionary<string, string?>
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant, [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = no.Refusal,
            }), [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }
    }

    public static Caller? Read(ClaimsPrincipal p) =>
        Guid.TryParse(p.GetClaim(Claims.Subject), out var a) && p.GetClaim(StampClaim) is { } s && p.GetAuthorizationId() is { } i ? new(a, s, i) : null;

    /// <summary>DOOR-2, 3: no call to Store. Cheap checks first, the database last.</summary>
    static async Task<string> Store(Tx t, OpenIddictRequest ask, Challenges challenges, ITicketOpener opener, DoorSettings set)
    {
        var k = opener.Open((string?)ask["ticket"] ?? "") ?? throw new Refuse(Refusals.TicketBad);
        if (k.App != set.App || !k.Owns) throw new Refuse(Refusals.WrongGame);
        var until = challenges.Until(k.Said) ?? throw new Refuse(Refusals.TicketBad);
        if (until <= t.Now || k.At < t.Now - Challenges.Life || k.At > t.Now + Challenges.Life) throw new Refuse(Refusals.TicketOld);
        if (await t.Do("insert into door.used_challenge (hash, until) values (@hash, @until) on conflict do nothing", new { hash = Challenges.Hash(k.Said), until }) == 0)
            throw new Refuse(Refusals.TicketUsed);
        return k.Store;
    }

    /// <summary>DOOR-1: this login leads to one account, for ever; the unique key of the table decides when many come at once.</summary>
    static async Task<Caller> Enter(Tx t, Tables db, UserManager<Account> users, Accounts accounts, string provider, string login)
    {
        for (var turn = 1; ; turn++)
        {
            var a = await t.One<(Guid Id, string Stamp, DateTimeOffset? Until, Guid? Case)?>("""
                select a."Id", a."SecurityStamp", a."ShutUntil", a."ShutCase" from door.login l join door.account a on a."Id" = l."UserId"
                where l."LoginProvider" = @provider and l."ProviderKey" = @login for share of a
                """, new { provider, login });
            if (a is { } x) return x.Until > t.Now ? throw Accounts.Shut(x.Until, x.Case) : new(x.Id, x.Stamp, "");
            var hash = accounts.Hash(provider, login);
            await db.Database.CurrentTransaction!.CreateSavepointAsync("fresh");
            await accounts.Login(t, hash);                         // first logins of one person queue here, and a ban of him waits too
            if (await t.One<bool>("""select exists (select from door.login where "LoginProvider" = @provider and "ProviderKey" = @login)""", new { provider, login }))
            {
                await db.Database.CurrentTransaction!.RollbackToSavepointAsync("fresh"); continue;      // somebody was faster: lets go of the row and reads him
            }
            if (await accounts.Last(t, hash) is { } shut) throw Accounts.Shut(shut.Until, shut.Case);
            var id = await accounts.Paid(t, hash) ?? t.Chance.Id();
            var fresh = new Account { Id = id, UserName = id.ToString("N") };
            try
            {
                foreach (var step in new Func<Task<IdentityResult>>[] { () => users.CreateAsync(fresh), () => users.AddLoginAsync(fresh, new UserLoginInfo(provider, login, null)) })
                    if (await step() is { Succeeded: false } no) throw new DbUpdateException("somebody was faster: " + string.Join(" ", no.Errors.Select(x => x.Code)));
                await accounts.Now(t, hash, id);
                return new(id, fresh.SecurityStamp!, "");
            }
            catch (DbUpdateException e) when (turn < 5 && e.InnerException is null or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                await db.Database.CurrentTransaction!.RollbackToSavepointAsync("fresh"); db.ChangeTracker.Clear();
            }
        }
    }
}
