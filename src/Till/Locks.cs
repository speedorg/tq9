using Online.Contract;
using Online.Shell;

namespace Online.Till;

/// <summary>Money went back for a reason that locks: he buys nothing until a person has looked.</summary>
public sealed record LockEntry(string Order, string Why);
public sealed record UnlockEntry(string Order, string[] Why, string By);

// Who buys nothing until a person has looked, and why (TILL-17)
public sealed partial class Books
{
    /// <summary>Bank, fraud and a word we do not know lock his buying, before and apart from the booking, which the flood of TILL-10 may hold up. The same word again never locks twice: a person has judged it.</summary>
    static async Task<string?> Because(Tx t, Order o, string? said)
    {
        // that he wished it too says nothing: the bank may have been faster
        if (said == null && o.State == "back") return null; var why = said ?? "not said";
        if (why is "asked" or "support" || await t.One<bool>("select exists (select from till.locked where order_id = @Id and why = @why) or (select count(*) >= 20 from till.locked where order_id = @Id and not judged)", new { o.Id, why })) return why;
        var e = new LockEntry(o.Id.ToString(), why); await t.Journal("lock", e); await SetLock(t, e, t.Now); return why;
    }
    /// <summary>What the database cannot keep (a zero, half a letter) would leave the whole payback unbooked.</summary>
    static string? Plain(string? word) => word == null ? null : string.Concat(word.Take(40).Select(c => char.IsControl(c) || char.IsSurrogate(c) ? '?' : c));
    static Task<bool> Locked(Tx t, Guid account) => t.One<bool>("select exists (select from till.locked l join till.orders o on o.id = l.order_id where o.account = @account and not l.judged)", new { account });
    /// <summary>Does this order's owner have to wait for a person?</summary>
    public static Task<bool> LockedFor(Tx t, long id) => t.One<bool>("select exists (select from till.locked l join till.orders o on o.id = l.order_id where o.account = (select account from till.orders where id = @id) and not l.judged)", new { id });
    /// <summary>A person has looked at this order and lets its owner buy again.</summary>
    /// <param name="why">The words he saw. Another one by now = look again.</param>
    public static async Task Unlock(Tx t, long id, string[] why, string by, Guid request)
    {
        if (await Held(t, id) == null) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (await t.Did(request, "unlock", "order", id.ToString()))
        {
            var had = System.Text.Json.JsonSerializer.Deserialize<UnlockEntry>((await t.One<string>("select body from till.journal where id = @request", new { request }))!, JournalFile.Form)!;
            if (had.Why.ToHashSet().SetEquals(why)) return; throw new Refuse(Refusals.BadRequest);
        }
        var open = await t.Many<string>("select why from till.locked where order_id = @id and not judged", new { id });
        if (!open.ToHashSet().SetEquals(why)) throw new Refuse(Refusals.AmountChanged, 409) { Which = [.. open] };
        var e = new UnlockEntry(id.ToString(), why, by); await t.Journal("unlock", e, request); await SetUnlock(t, e);
    }
    /// <summary>Money that went back and why, first what a person still has to look at.</summary>
    static async Task<BackRow[]> Backs(Tx t) => [.. (await t.Many<(long Id, Guid Account, string? Why, bool Locks, DateTimeOffset? At)>("""
        (select o.id, o.account, l.why, true, l.at from till.locked l join till.orders o on o.id = l.order_id where not l.judged order by l.at desc limit 200)
        union all (select id, account, back_why, false, back_at from till.orders o where back_at is not null and state = 'back' and not exists (select from till.locked l where l.order_id = o.id and not l.judged) order by back_at desc limit 200)
        """)).Select(b => new BackRow(b.Id.ToString(), b.Account.ToString(), b.Why, b.Locks, b.At))];
    static async Task SetLock(Tx t, LockEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order); await t.Do("insert into till.locked (order_id, why, at) values (@id, @Why, @at) on conflict do nothing", new { id, e.Why, at });
        await t.Do("update till.orders set back_why = @Why where id = @id", new { id, e.Why });
    }
    static Task SetUnlock(Tx t, UnlockEntry e) => t.Do("update till.locked set judged = true where order_id = @id and why = any(@Why)", new { id = long.Parse(e.Order), e.Why });
}
