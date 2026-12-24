using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Bans;

public sealed record BanEntry(Guid Case, Guid Account, string Reason, string By, DateTimeOffset Until, byte[][] Hashes, Guid? Also);
public sealed record FreeEntry(Guid Account, string By);

public sealed class Cases(Accounts accounts, Passes passes)
{
    public static readonly string[] Reasons = ["cheating", "abuse", "law", "payment", "other"];

    public async Task<Yes> Ban(Tx t, BanAsk a)
    {
        if (!Guid.TryParse(a.Request, out var c) || !Guid.TryParse(a.Account, out var account) || !Reasons.Contains(a.Reason) || a.By is not { Length: > 0 and <= 40 } || a.Until <= t.Now || a.Note?.Length > 500)
            throw new Refuse(Refusals.BadRequest);
        var there = await accounts.Take(t, account) != null;
        // a second sending of the same ban changes nothing, but waits for the journal like the first
        if (await t.One<Guid?>("select id from bans.ban_case where id = @c", new { c }) != null) return new();
        List<byte[]> hashes; Guid? also = null;
        if (there) hashes = await accounts.Hashes(t, account);
        else
        {
            // deleted himself first: the kept hash still leads to his login (DOOR-9)
            var (hash, now) = await accounts.Deleted(t, account);
            if (hash == null) throw new Refuse(Refusals.NoSuchAccount, 404);
            hashes = [hash]; also = now != null ? await accounts.Take(t, now.Value) : null;
        }
        var e = new BanEntry(c, account, a.Reason, a.By, a.Until ?? Accounts.ForGood, hashes.ToArray(), also);
        await t.Journal("ban", e); await Set(t, e);
        if (a.Note != null) await t.Do("update bans.ban_case set note = @Note where id = @c", new { a.Note, c });
        return new();
    }
    /// <summary>BAN-1: dead sessions, news to all his communities, case: in the transaction of the journal row. Also called by the replay.</summary>
    public async Task Set(Tx t, BanEntry e)
    {
        await t.Do("insert into bans.ban_case (id, account, reason, by_whom, until, made) values (@Case, @Account, @Reason, @By, @Until, @Now) on conflict do nothing", new { e.Case, e.Account, e.Reason, e.By, e.Until, t.Now });
        foreach (var who in e.Also is { } also ? new[] { e.Account, also } : [e.Account])
        {
            await accounts.ShutOut(t, who, e.Case, e.Until, who == e.Account ? e.Hashes : []);
            await passes.Tell(t, who, NewsKinds.Banned, e.Until == Accounts.ForGood ? null : e.Until);
        }
    }
    /// <summary>Lifts all bans he has now. Written down even if there is none: the same request, sent again late, must not lift a ban made since.</summary>
    public async Task<Yes> Free(Tx t, UnbanAsk a)
    {
        if (!Guid.TryParse(a.Request, out var request) || !Guid.TryParse(a.Account, out var account) || a.By is not { Length: > 0 and <= 40 }) throw new Refuse(Refusals.BadRequest);
        // the last one: banned after the copy that was put back, so the replay knows the ban but not the account
        if (await accounts.Take(t, account) == null && (await accounts.Deleted(t, account)).Hash == null && !await t.One<bool>("select exists (select from bans.ban_case where account = @account)", new { account })) throw new Refuse(Refusals.NoSuchAccount, 404);
        if (await t.Did(request)) return new();
        var e = new FreeEntry(account, a.By);
        await t.Journal("free", e, request); await Set(t, e); return new();
    }
    public async Task Set(Tx t, FreeEntry e)
    {
        var ids = await t.Many<Guid>("update bans.ban_case set ended = @Now, ended_by = @By where account = @Account and ended is null returning id", new { t.Now, e.By, e.Account });
        foreach (var who in await accounts.LetIn(t, e.Account, ids.ToArray())) await passes.Tell(t, who, NewsKinds.Unbanned, null);
    }
    /// <summary>Returns the numbers of his cases; the login he leaves behind may still be shut by one of them.</summary>
    public async Task<Guid[]> Forget(Tx t, Guid account) => (await t.Many<Guid>("delete from bans.ban_case where account = @account returning id", new { account })).ToArray();
}
