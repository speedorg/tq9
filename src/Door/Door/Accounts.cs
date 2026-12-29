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
    public DateTimeOffset? ShutUntil { get; set; }           // Accounts.ForGood = for good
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

public sealed record BuyerEntry(Guid Account, byte[] Hash);

/// <summary>One who asked to be deleted. All that his going needs is in here: a restore may forget his account.</summary>
public sealed class Leaving
{
    public Guid Account { get; init; }
    public long Id { get; init; }
    public DateTimeOffset Due { get; init; }
    public byte[][] Hashes { get; init; } = [];
    public Guid[] Communities { get; init; } = [];
    public Guid[] Persons { get; init; } = [];
}

/// <summary>What the module Door does with accounts. Every other module reaches them only through here.</summary>
public sealed class Accounts(KeyFolder keys)
{
    sealed record Row(string Stamp, DateTimeOffset? ShutUntil, Guid? ShutCase, string? Session);
    public static readonly DateTimeOffset ForGood = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan KeepAfterDeletion = TimeSpan.FromDays(30);

    /// <summary>DOOR-6: account there, not shut out, same stamp, session not ended. Its row stays held until the commit.</summary>
    /// <param name="settling">Also for one who asked to be deleted: he may look, log out and take it back, nothing else (DEL-7).</param>
    public async Task Hold(Tx t, Caller who, bool alone = false, bool settling = false)
    {
        if (alone) await Take(t, who.Account);        // everybody takes the number before the row, so two of them never wait for each other
        var r = await t.One<Row>($"""
            select a."SecurityStamp" as stamp, a."ShutUntil" as shutuntil, a."ShutCase" as shutcase,
              (select s."Status" from door."OpenIddictAuthorizations" s where s."Id" = @Session) as session
            from door.account a where a."Id" = @Account for {(alone ? "update" : "share")} of a
            """, who);
        if (r != null && r.ShutUntil > t.Now) throw Shut(r.ShutUntil, r.ShutCase);
        if (r == null || r.Stamp != who.Stamp || r.Session != "valid") throw new Refuse(Refusals.SessionOver, 401);
        // a question of its own: only now that he is held can no wish be on its way that we do not see
        if (!settling && await t.One<(long Id, DateTimeOffset Due)?>("select id, due from door.deletion where account = @Account", who) is { } d) throw new Refuse(Refusals.BeingSettled, 403) { Case = d.Id.ToString(), Until = d.Due };
    }
    public static Refuse Shut(DateTimeOffset? until, Guid? c) =>
        new(Refusals.Banned, 403) { Case = c?.ToString(), Until = until == ForGood ? null : until };

    /// <summary>Held against deletion while a community acts for them; always in the same order.</summary>
    public async Task Share(Tx t, IEnumerable<Guid> accounts)
    {
        var ids = accounts.ToArray(); await t.Do("select pg_advisory_xact_lock_shared(hashtextextended(id::text, 5)) from (select unnest(@ids) as id order by 1) a", new { ids });
        await t.Do("""select 1 from door.account where "Id" = any(@ids) order by "Id" for share""", new { ids });
    }
    /// <summary>Held by his number too: a restore may have forgotten his row, and he still travels.</summary>
    public async Task<Guid?> Take(Tx t, Guid account)
    {
        await t.Do("select pg_advisory_xact_lock(hashtextextended(@account::text, 5))", new { account }); return await t.One<Guid?>("""select "Id" from door.account where "Id" = @account for update""", new { account });
    }
    /// <summary>Who of these may not go anywhere now, and why. They are held.</summary>
    public async Task<Dictionary<Guid, string>> Barred(Tx t, Guid[] accounts) => (await t.Many<(Guid Account, string Why)>($"""
        select account, '{Refusals.BeingSettled}' from door.deletion where account = any(@accounts) and not exists (select from door.account a where a."Id" = account and a."ShutUntil" > @Now)
        union all select "Id", '{Refusals.Banned}' from door.account where "Id" = any(@accounts) and "ShutUntil" > @Now
        """, new { accounts, t.Now })).ToDictionary(r => r.Account, r => r.Why);

    public Task EndSession(Tx t, Caller who) => t.Do("""update door."OpenIddictAuthorizations" set "Status" = 'revoked' where "Id" = @Session""", who);
    /// <summary>A new stamp ends every session, also one that is just being made (DOOR-7).</summary>
    public Task EndAll(Tx t, Guid account) => t.Do("""update door.account set "SecurityStamp" = @s where "Id" = @account""", new { account, s = Stamp(t.Chance) });
    /// <summary>After a restore. A way in names its session, and no session is left; so no account needs a new stamp.</summary>
    public async Task EndEverybody(Tx t)
    {
        await t.Do("""truncate door."OpenIddictTokens", door."OpenIddictAuthorizations" cascade""");
    }
    public static string Stamp(Chance c) => Convert.ToHexString(c.Bytes(20));

    /// <summary>A login as nobody can turn it back without our key (DOOR-9).</summary>
    public byte[] Hash(string provider, string login) => HMACSHA256.HashData(keys.Hash, Encoding.UTF8.GetBytes(provider + ":" + login));
    public async Task<List<byte[]>> Hashes(Tx t, Guid account) =>
        (await t.Many<(string P, string K)>("""select "LoginProvider", "ProviderKey" from door.login where "UserId" = @account""", new { account })).Select(l => Hash(l.P, l.K)).ToList();

    /// <summary>The row of this login, made if it is new, held until the commit.</summary>
    public Task<Guid?> Login(Tx t, byte[] hash) =>
        t.One<Guid?>("insert into door.login_hash as h (hash) values (@hash) on conflict (hash) do update set hash = h.hash returning now_account", new { hash });
    /// <summary>The same, but first the account that uses it: everybody takes account before login, so two bans never wait for each other.</summary>
    async Task<Guid?> Held(Tx t, byte[] hash)
    {
        if (await t.One<Guid?>("select now_account from door.login_hash where hash = @hash", new { hash }) is { } now) await Take(t, now);
        return await Login(t, hash);
    }
    /// <summary>Holds an account for an act of the staff, or, when he deleted himself, whatever his kept number still leads to (DOOR-9); also when a restore forgot the account of one who paid (TILL-14). No logins = never heard of him.</summary>
    public async Task<List<byte[]>> Reach(Tx t, Guid account)
    {
        if (await Take(t, account) != null) return await Hashes(t, account);
        var kept = await t.Many<byte[]>("select hash from door.gone_account where account = @account and kept_until > @Now union select hash from door.shut_by where account = @account and until > @Now union select hash from door.buyer where account = @account", new { account, t.Now });
        foreach (var hash in kept) await Held(t, hash);
        return kept;
    }
    /// <summary>TILL-14: who pays is written down with his number, so that he gets the same one again if a restore forgets the account. Returns the name the shop knows him by.</summary>
    public async Task<string> Buyer(Tx t, Guid account) => await Lasts(t, account) ?? throw new Refuse(Refusals.SessionOver, 401);
    /// <summary>The name the shop knows him by, for whoever only looks.</summary>
    public async Task<string> Named(Tx t, Guid account) => (await Logins(t, account)).FirstOrDefault().K ?? throw new Refuse(Refusals.SessionOver, 401);
    static Task<List<(string P, string K)>> Logins(Tx t, Guid account) => t.Many<(string P, string K)>("""select "LoginProvider", "ProviderKey" from door.login where "UserId" = @account order by "LoginProvider" = 'store' desc, 1, 2""", new { account });
    /// <summary>The same for whoever travels or owns a community. Null = a restore forgot his account and he has not come back yet: then the line is there already.</summary>
    public async Task<string?> Lasts(Tx t, Guid account)
    {
        var logins = await Logins(t, account);
        foreach (var hash in logins.Select(l => Hash(l.P, l.K)))
            if (!await t.One<bool>("select exists (select from door.buyer where account = @account and hash = @hash)", new { account, hash })) { var e = new BuyerEntry(account, hash); await t.Journal("buyer", e); await SetBuyer(t, e); }
        return logins.Count > 0 ? logins[0].K : null;
    }
    /// <summary>Has he ever paid? Known also when a restore forgot his account.</summary>
    public Task<bool> Bought(Tx t, Guid account) => t.One<bool>("select exists (select from door.buyer where account = @account)", new { account });
    /// <summary>An order goes to the till; the account is held. When the till has answered, <see cref="Ordered"/>. Without an answer it may still arrive for a while.</summary>
    public async Task<Guid> Orders(Tx t, Guid account) { var id = t.Chance.Id(); await t.Do("insert into door.buying (id, account, began) values (@id, @account, clock_timestamp())", new { id, account }); return id; }
    public Task Ordered(Tx t, Guid id) => t.Do("update door.buying set ended = clock_timestamp() where id = @id", new { id });
    /// <summary>The clock of the database, the one that all copies share.</summary>
    public Task<DateTimeOffset?> Clock(Tx t) => t.One<DateTimeOffset?>("select clock_timestamp()");
    /// <summary>Could the till, asked at this moment, have missed an order of his? (DEL-6)</summary>
    public Task<bool> Buying(Tx t, Guid account, DateTimeOffset asked) =>
        t.One<bool>("select exists (select from door.buying where account = @account and (ended >= @asked or ended is null and began > @from))", new { account, asked, from = asked.AddSeconds(-40) });
    /// <summary>Did anybody ever have a purse at a till? Asked of the database, so that a door without the address of the till knows it too (DEL-6).</summary>
    public Task<bool> TillUsed(Tx t) => t.One<bool>("select door.till_used()");
    /// <summary>TILL-20: today he got a pass. The till is told by itself, afterwards.</summary>
    public Task Visited(Tx t, Guid account, long coins) => t.Do("insert into door.visit (account, day, coins, ask_at) values (@account, @day, @coins, @Now) on conflict do nothing", new { account, day = Today(t), coins, t.Now });
    /// <summary>Days the till has not answered for. Taking one moves its next time on, so two copies do not do the same, and one that dies loses nothing. A day the till would not take any more is left to the sweep.</summary>
    public Task<List<(Guid Account, DateOnly Day, long Coins)>> Visits(Tx t) =>
        t.Many<(Guid, DateOnly, long)>("update door.visit set ask_at = @next where (account, day) in (select account, day from door.visit where not told and ask_at <= @Now and day >= @first order by ask_at limit 50 for update skip locked) returning account, day, coins", new { t.Now, next = t.Now.AddSeconds(10), first = Today(t).AddDays(-35) });
    static DateOnly Today(Tx t) => DateOnly.FromDateTime(t.Now.UtcDateTime);
    public Task Told(Tx t, Guid account, DateOnly day) => t.Do("update door.visit set told = true, ask_at = clock_timestamp() where account = @account and day = @day", new { account, day });
    /// <summary>DEL-6: coins of a day are on their way to the till, or came there after it was asked: by the clock of the database, as with orders.</summary>
    public Task<bool> Finding(Tx t, Guid account, DateTimeOffset asked) => t.One<bool>("select exists (select from door.visit where account = @account and (not told and day >= @first or ask_at >= @asked))", new { account, asked, first = Today(t).AddDays(-36) });
    public Task SetBuyer(Tx t, BuyerEntry e) => t.Do("insert into door.buyer (account, hash) values (@Account, @Hash) on conflict do nothing", e);
    /// <summary>The number this login paid under, if that account is gone since a restore.</summary>
    public Task<Guid?> Paid(Tx t, byte[] hash) => t.One<Guid?>("""select b.account from door.buyer b where b.hash = @hash and not exists (select from door.account a where a."Id" = b.account) limit 1""", new { hash });
    public async Task Now(Tx t, byte[] hash, Guid account)
    {
        if (await t.Do("update door.login_hash set now_account = @account where hash = @hash", new { hash, account }) != 1) throw new InvalidOperationException("the row of this login is not held");
    }
    /// <summary>Of all bans on this login the one that ends last (BAN-5).</summary>
    public Task<(DateTimeOffset Until, Guid Case)?> Last(Tx t, byte[] hash) =>
        t.One<(DateTimeOffset Until, Guid Case)?>("select until, case_id from door.shut_by where hash = @hash and until > @Now order by until desc, case_id limit 1", new { hash, t.Now });

    /// <summary>Shuts these logins, whoever uses them now: also a new account of one who had deleted himself, or an older one that a restore brought back. Returns who it hits, and until when.</summary>
    public async Task<List<(Guid Who, DateTimeOffset? Until)>> ShutOut(Tx t, Guid account, Guid c, DateTimeOffset until, IReadOnlyList<byte[]> hashes)
    {
        var hit = new List<(Guid, DateTimeOffset?)>();
        foreach (var hash in hashes)
        {
            var who = await Held(t, hash);
            await t.Do("insert into door.shut_by (hash, case_id, account, until) values (@hash, @c, @account, @until) on conflict do nothing", new { hash, c, account, until });
            if (who == null) { foreach (var one in await Forgotten(t, hash)) hit.Add((one, await Settle(t, hash, one))); continue; }
            await EndAll(t, who.Value); hit.Add((who.Value, await Settle(t, hash, who.Value)));
        }
        return hit;
    }
    /// <summary>Lifts the bans made on this number, wherever they hold somebody. Another ban on the same login stays.</summary>
    public async Task<List<(Guid Who, DateTimeOffset? Until)>> LetIn(Tx t, Guid account)
    {
        var hit = new List<(Guid, DateTimeOffset?)>();
        foreach (var hash in await t.Many<byte[]>("select distinct hash from door.shut_by where account = @account", new { account }))
        {
            var who = await Held(t, hash);
            await t.Do("delete from door.shut_by where hash = @hash and account = @account", new { hash, account });
            foreach (var one in who is { } w ? [w] : await Forgotten(t, hash)) hit.Add((one, await Settle(t, hash, one)));
        }
        return hit;
    }
    /// <summary>A restore forgot his account, the journal did not: the communities he travelled between know him still.</summary>
    static Task<List<Guid>> Forgotten(Tx t, byte[] hash) => t.Many<Guid>("select account from door.buyer where hash = @hash order by account", new { hash });
    async Task<DateTimeOffset?> Settle(Tx t, byte[] hash, Guid who)
    {
        var last = await Last(t, hash);
        await t.Do("""update door.account set "ShutUntil" = @until, "ShutCase" = @c where "Id" = @who""", new { who, until = last?.Until, c = last?.Case });
        return last?.Until;
    }
    public Task<Leaving?> Leaving(Tx t, Guid account) => t.One<Leaving?>("select account, id, due, hashes, communities, persons from door.deletion where account = @account for update", new { account });
    public Task Leaves(Tx t, Leaving who) => t.Do("""
        insert into door.deletion (account, id, due, hashes, communities, persons) values (@Account, @Id, @Due, @Hashes, @Communities, @Persons)
        on conflict (account) do update set id = @Id, due = @Due, hashes = @Hashes, communities = @Communities, persons = @Persons
        """, who);
    public Task Stays(Tx t, Guid account, long id) => t.Do("delete from door.deletion where account = @account and id = @id", new { account, id });
    /// <summary>The journal is lost: whether somebody took it back nobody knows any more. All of them get their full time again.</summary>
    public Task Longer(Tx t, DateTimeOffset due) => t.Do("update door.deletion set due = greatest(due, @due)", new { due });
    /// <summary>Any one of those whose days are over.</summary>
    public Task<Guid?> Over(Tx t) => t.One<Guid?>("select account from door.deletion where due <= @Now order by random() limit 1", new { t.Now });
    public Task<bool> Deleted(Tx t, Guid account) => t.One<bool>("select exists (select from door.gone_account where account = @account and kept_until > @Now)", new { account, t.Now });
    /// <summary>Removes the person; leaves the keyed hash for 30 days or as long as a ban lasts.</summary>
    public async Task Forget(Tx t, Guid account, IReadOnlyList<byte[]> hashes, DateTimeOffset keep)
    {
        foreach (var hash in hashes)
        {
            if (await Login(t, hash) == account) await t.Do("update door.login_hash set now_account = null where hash = @hash", new { hash });
            await t.Do("insert into door.gone_account (account, hash, kept_until) values (@account, @hash, @keep) on conflict do nothing", new { account, hash, keep });
        }
        await t.Do("delete from door.buyer where account = @account", new { account }); await t.Do("delete from door.buying where account = @account", new { account }); await t.Do("delete from door.visit where account = @account", new { account }); await t.Do("delete from door.deletion where account = @account", new { account });
        await t.Do("""delete from door."OpenIddictTokens" where "Subject" = @s""", new { s = account.ToString() });
        await t.Do("""delete from door."OpenIddictAuthorizations" where "Subject" = @s""", new { s = account.ToString() });
        await t.Do("""delete from door.account where "Id" = @account""", new { account });
    }
    const int Batch = 1000;
    /// <summary>DOOR-12: removes what is over. Each batch commits by itself and goes on where the last one ended, so none is slower because there is more. A row that somebody holds, another copy too, is left for the next time.</summary>
    public async Task Sweep(Work work, Gate gate, CancellationToken stop)
    {
        Task<T> In<T>(Func<Tx, Task<T>> act) => work.In(async t => { await gate.Same(t); return await act(t); }, stop: stop);
        var now = await In(t => Task.FromResult(t.Now));          // one moment for all of it: what is over only since then waits, else a flood would never let it end
        async Task Over(string table, string when, TimeSpan age = default, string also = "true")
        {
            for (DateTimeOffset? from = DateTimeOffset.UnixEpoch; from != null;)
                from = await In(async t =>
                {
                    var gone = await t.Many<DateTimeOffset>($"""
                        delete from door.{table} where ctid = any(array(select ctid from door.{table} where {when} >= @from and {when} < @old and {also} order by {when} limit {Batch} for update skip locked)) returning {when}
                        """, new { from, old = now - age });
                    return gone.Count == Batch ? gone.Max() : (DateTimeOffset?)null;
                });
        }
        await Over("shut_by", "until"); await Over("gone_account", "kept_until");
        const string free = "now_account is null and not exists (select from door.shut_by b where b.hash = h.hash) and not exists (select from door.gone_account g where g.hash = h.hash)";
        for (byte[]? last = []; last != null;)
            last = await In(async t =>
            {
                var some = await t.Many<byte[]>($"select hash from door.login_hash where now_account is null and hash > @last order by hash limit {Batch}", new { last });
                // held first, then looked at again: who was banned or came in meanwhile keeps his row (DOOR-9)
                var held = await t.Many<byte[]>($"select hash from door.login_hash h where hash = any(@some) and {free} for update skip locked", new { some = some.ToArray() });
                await t.Do($"delete from door.login_hash h where hash = any(@held) and {free}", new { held = held.ToArray() });
                return some.Count == Batch ? some[^1] : null;
            });
        await Over("buying", "began", TimeSpan.FromHours(1)); await Over("used_challenge", "until"); await Over("visit", "ask_at", TimeSpan.FromDays(3), "told"); await Over("visit", "ask_at", TimeSpan.FromDays(36));       // a day nobody told waits as long as the till would take it
        // a refresh token's row lives as long as the session could, also when it was used: a thief's late try must still be seen (DOOR-5)
        await Over("\"OpenIddictTokens\"", "\"ExpirationDate\"");
        for ((DateTimeOffset At, string Id)? last = (DateTimeOffset.UnixEpoch, ""); last is var (at, id);)
            last = await In(async t =>
            {
                var some = await t.Many<(DateTimeOffset At, string Id)>($"""
                    select "CreationDate", "Id" from door."OpenIddictAuthorizations" where "CreationDate" < @old and ("CreationDate", "Id") > (@at, @id) order by 1, 2 limit {Batch}
                    """, new { old = now - TimeSpan.FromDays(1), at, id });
                await t.Do("""
                    delete from door."OpenIddictAuthorizations" where "Id" = any(array(select s."Id" from door."OpenIddictAuthorizations" s
                        where s."Id" = any(@some) and not exists (select from door."OpenIddictTokens" k where k."AuthorizationId" = s."Id") for update skip locked))
                    """, new { some = some.Select(x => x.Id).ToArray() });
                return some.Count == Batch ? some[^1] : ((DateTimeOffset, string)?)null;
            });
    }
}
