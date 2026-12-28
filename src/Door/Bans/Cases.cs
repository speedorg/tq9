using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Bans;

public sealed record BanEntry(Guid Case, Guid Account, string Reason, string By, DateTimeOffset Until, byte[][] Hashes, DateTimeOffset Made);
public sealed record FreeEntry(Guid Account, string By);

public sealed class Cases(Accounts accounts, Passes passes)
{
    public static readonly string[] Reasons = ["cheating", "abuse", "law", "payment", "other"];

    public async Task<Yes> Ban(Tx t, BanAsk a)
    {
        if (!Guid.TryParse(a.Request, out var c) || !Guid.TryParse(a.Account, out var account) || !Reasons.Contains(a.Reason) || a.By is not { Length: > 0 and <= 40 } || a.Until <= t.Now || a.Note?.Length > 500)
            throw new Refuse(Refusals.BadRequest);
        var hashes = await accounts.Reach(t, account);
        // a second sending of the same ban changes nothing, also when it was lifted or he was deleted since; but it waits for the file like the first
        if (await t.Did(c, "ban", "account", account)) return new();
        if (hashes.Count == 0) throw new Refuse(Refusals.NoSuchAccount, 404);
        var e = new BanEntry(c, account, a.Reason, a.By, a.Until is { } u && u < Accounts.ForGood ? u : Accounts.ForGood, hashes.ToArray(), t.Now);
        await t.Journal("ban", e, c); await Set(t, e);
        // the note is not in the file, which nobody can delete from: it may hold words about a person (DEL-2)
        if (a.Note != null) await t.Do("update bans.ban_case set note = @Note where id = @c", new { a.Note, c });
        return new();
    }
    /// <summary>BAN-1: dead sessions, news to all his communities, case: in the transaction of the journal row. Also called by the replay.</summary>
    public async Task Set(Tx t, BanEntry e)
    {
        await t.Do("insert into bans.ban_case (id, account, reason, by_whom, until, made) values (@Case, @Account, @Reason, @By, @Until, @Made) on conflict do nothing", e);
        foreach (var (who, until) in await accounts.ShutOut(t, e.Account, e.Case, e.Until, e.Hashes)) await Tell(t, who, until);
    }
    /// <summary>The news say what holds now, not what was just done: of two bans the longer one.</summary>
    Task Tell(Tx t, Guid who, DateTimeOffset? until) => until == null ? passes.Tell(t, who, NewsKinds.Unbanned, null) : passes.Tell(t, who, NewsKinds.Banned, until == Accounts.ForGood ? null : until);
    /// <summary>Lifts all bans he has now. Written down even if there is none: the same request, sent again late, must not lift a ban made since.</summary>
    public async Task<Yes> Free(Tx t, UnbanAsk a)
    {
        if (!Guid.TryParse(a.Request, out var request) || !Guid.TryParse(a.Account, out var account) || a.By is not { Length: > 0 and <= 40 }) throw new Refuse(Refusals.BadRequest);
        // the last one: banned after the copy that was put back, so the replay knows the ban but not the account
        if ((await accounts.Reach(t, account)).Count == 0 && !await t.One<bool>("select exists (select from bans.ban_case where account = @account)", new { account })) throw new Refuse(Refusals.NoSuchAccount, 404);
        if (await t.Did(request, "free", "account", account)) return new();
        var e = new FreeEntry(account, a.By);
        await t.Journal("free", e, request); await Set(t, e); return new();
    }
    public async Task Set(Tx t, FreeEntry e)
    {
        await t.Do("update bans.ban_case set ended = @Now, ended_by = @By where account = @Account and ended is null", new { t.Now, e.By, e.Account });
        foreach (var (who, until) in await accounts.LetIn(t, e.Account)) await Tell(t, who, until);
    }
    /// <summary>The login he leaves behind may still be shut: the door keeps that (DOOR-9).</summary>
    public Task Forget(Tx t, Guid account) => t.Do("delete from bans.ban_case where account = @account", new { account });
}
