using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Online.Contract;
using Online.Shell;
using System.Security.Cryptography;
using System.Text;

namespace Online.Door;

/// <summary>An account: a random number, a stamp, and "shut out until". No name, no mail, no password.</summary>
public sealed class Account : IdentityUser<Guid>
{
    public DateTimeOffset? ShutUntil { get; set; }           // DateTimeOffset.MaxValue = for good
    public Guid? ShutCase { get; set; }
}

/// <summary>The tables of ASP.NET Core Identity and OpenIddict, in our schema. db/001 is written from this model; a test compares them.</summary>
public sealed class Tables(DbContextOptions<Tables> o) : IdentityUserContext<Account, Guid>(o)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.HasDefaultSchema("door");
        b.Entity<Account>(e =>
        {
            e.ToTable("account");
            e.Ignore(a => a.Email); e.Ignore(a => a.NormalizedEmail); e.Ignore(a => a.EmailConfirmed); e.Ignore(a => a.PasswordHash); e.Ignore(a => a.PhoneNumber);
            e.Ignore(a => a.PhoneNumberConfirmed); e.Ignore(a => a.TwoFactorEnabled); e.Ignore(a => a.LockoutEnabled); e.Ignore(a => a.LockoutEnd); e.Ignore(a => a.AccessFailedCount);
        });
        b.Entity<IdentityUserLogin<Guid>>(e => { e.ToTable("login"); e.Ignore(l => l.ProviderDisplayName); });
        b.Entity<IdentityUserClaim<Guid>>().ToTable("account_claim");
        b.Entity<IdentityUserToken<Guid>>().ToTable("account_token");
        b.UseOpenIddict();
    }
}

/// <summary>Who asks: taken from the signed token, never from the request.</summary>
public sealed record Caller(Guid Account, string Stamp, string Session);

/// <summary>What the module Door does with accounts. Every other module reaches them only through here.</summary>
public sealed class Accounts(KeyFolder keys)
{
    sealed record Row(string Stamp, DateTimeOffset? ShutUntil, Guid? ShutCase, string? Session);
    public static readonly DateTimeOffset ForGood = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan KeepAfterDeletion = TimeSpan.FromDays(30);

    /// <summary>DOOR-6: account there, not shut out, same stamp, session not ended. Its row stays held until the commit.</summary>
    public async Task Hold(Tx t, Caller who, bool alone = false)
    {
        var r = await t.One<Row>($"""
            select a."SecurityStamp" as stamp, a."ShutUntil" as shutuntil, a."ShutCase" as shutcase,
              (select s."Status" from door."OpenIddictAuthorizations" s where s."Id" = @Session) as session
            from door.account a where a."Id" = @Account for {(alone ? "update" : "share")} of a
            """, who);
        if (r != null && r.ShutUntil > t.Now) throw Shut(r.ShutUntil, r.ShutCase);
        if (r == null || r.Stamp != who.Stamp || r.Session != "valid") throw new Refuse(Refusals.SessionOver, 401);
    }
    public static Refuse Shut(DateTimeOffset? until, Guid? c) =>
        new(Refusals.Banned, 403) { Case = c?.ToString(), Until = until == ForGood ? null : until };

    public Task<Guid?> Take(Tx t, Guid account) => t.One<Guid?>("""select "Id" from door.account where "Id" = @account for update""", new { account });

    public Task EndSession(Tx t, Caller who) => t.Do("""update door."OpenIddictAuthorizations" set "Status" = 'revoked' where "Id" = @Session""", who);
    /// <summary>A new stamp ends every session, also one that is just being made (DOOR-7).</summary>
    public Task EndAll(Tx t, Guid account) => t.Do("""update door.account set "SecurityStamp" = @s where "Id" = @account""", new { account, s = Stamp(t.Chance) });
    public async Task EndEverybody(Tx t)
    {
        await t.Do("""update door.account set "SecurityStamp" = gen_random_uuid()::text""");
        await t.Do("""truncate door."OpenIddictTokens", door."OpenIddictAuthorizations" cascade""");
    }
    public static string Stamp(Chance c) => Convert.ToHexString(c.Bytes(20));

    /// <summary>A login as nobody can turn it back without our key (DOOR-9).</summary>
    public byte[] Hash(string provider, string login) => HMACSHA256.HashData(keys.Hash, Encoding.UTF8.GetBytes(provider + ":" + login));
    public async Task<List<byte[]>> Hashes(Tx t, Guid account) =>
        (await t.Many<(string P, string K)>("""select "LoginProvider", "ProviderKey" from door.login where "UserId" = @account""", new { account })).Select(l => Hash(l.P, l.K)).ToList();

    public async Task ShutOut(Tx t, Guid account, Guid c, DateTimeOffset until, IReadOnlyList<byte[]> hashes)
    {
        await t.Do("""update door.account set "ShutUntil" = @until, "ShutCase" = @c, "SecurityStamp" = @s where "Id" = @account""", new { account, c, until, s = Stamp(t.Chance) });
        foreach (var hash in hashes)
            await t.Do("""
                insert into door.shut_login (hash, case_id, shut_until, kept_until) values (@hash, @c, @until, @until)
                on conflict (hash) do update set case_id = @c, shut_until = @until, kept_until = greatest(door.shut_login.kept_until, @until)
                """, new { hash, c, until });
    }
    /// <summary>Lifts these cases wherever they hold somebody: also the new account of one who had deleted himself. Returns who is free.</summary>
    public async Task<List<Guid>> LetIn(Tx t, Guid account, Guid[] cases)
    {
        cases = [.. cases, .. await t.Many<Guid>("select case_id from door.gone_account where account = @account and case_id is not null", new { account })];
        await t.Do("update door.shut_login set shut_until = null, case_id = null where case_id = any(@cases)", new { cases });
        return await t.Many<Guid>("""update door.account set "ShutUntil" = null, "ShutCase" = null where "ShutCase" = any(@cases) returning "Id" """, new { cases });
    }
    /// <summary>Somebody who deleted himself lately: his number still leads to his login and to whoever uses it now.</summary>
    public async Task<(byte[]? Hash, Guid? Now)> Deleted(Tx t, Guid account)
    {
        var r = await t.One<(byte[] Hash, Guid? Now)?>("""
            select g.hash, s.now_account from door.gone_account g join door.shut_login s on s.hash = g.hash where g.account = @account and g.kept_until > @Now limit 1 for update of s
            """, new { account, t.Now });
        return r is { } x ? x : (null, null);
    }
    /// <summary>Removes the person; leaves the keyed hash for 30 days or as long as the ban lasts.</summary>
    public async Task Forget(Tx t, Guid account, IReadOnlyList<byte[]> hashes, DateTimeOffset keep, Guid[] cases)
    {
        foreach (var hash in hashes)
        {
            await t.Do("""
                insert into door.gone_account (account, hash, case_id, kept_until) values (@account, @hash, (select case_id from door.shut_login where hash = @hash and case_id = any(@cases)), @keep) on conflict do nothing
                """, new { account, hash, keep, cases });
            await t.Do("""
                insert into door.shut_login (hash, kept_until) values (@hash, @keep)
                on conflict (hash) do update set now_account = null, kept_until = greatest(door.shut_login.kept_until, @keep)
                """, new { hash, keep });
        }
        await t.Do("""delete from door."OpenIddictTokens" where "Subject" = @s""", new { s = account.ToString() });
        await t.Do("""delete from door."OpenIddictAuthorizations" where "Subject" = @s""", new { s = account.ToString() });
        await t.Do("""delete from door.account where "Id" = @account""", new { account });
    }
    public async Task Sweep(Tx t)
    {
        await t.Do("delete from door.shut_login where kept_until < @now", new { now = t.Now });
        await t.Do("delete from door.gone_account where kept_until < @now", new { now = t.Now });
        await t.Do("delete from door.used_challenge where until < @now", new { now = t.Now });
        // a refresh token's row lives as long as the session could, also when it was used: a thief's late try must still be seen (DOOR-5)
        await t.Do("""delete from door."OpenIddictTokens" where "ExpirationDate" < @now""", new { now = t.Now });
        await t.Do("""
            delete from door."OpenIddictAuthorizations" s where s."CreationDate" < @old and not exists (select from door."OpenIddictTokens" k where k."AuthorizationId" = s."Id")
            """, new { old = t.Now - TimeSpan.FromDays(1) });
    }
}
