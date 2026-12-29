using Online.Shell;

namespace Online.Till;

/// <summary>Money went back for a reason that locks: he buys nothing until a person has looked.</summary>
public sealed record LockEntry(string Order, string Why);
public sealed record UnlockEntry(string Order, string[] Why, string By);

// Who buys nothing until a person has looked, and why (TILL-17)
public sealed partial class Books
{
    static Task<bool> Locked(Tx t, Guid account) => t.One<bool>("select exists (select from till.locked l join till.orders o on o.id = l.order_id where o.account = @account and not l.judged)", new { account });
    /// <summary>Does this order's owner have to wait for a person?</summary>
    public static Task<bool> LockedFor(Tx t, long id) => t.One<bool>("select exists (select from till.locked l join till.orders o on o.id = l.order_id where o.account = (select account from till.orders where id = @id) and not l.judged)", new { id });
    static async Task SetLock(Tx t, LockEntry e, DateTimeOffset at)
    {
        var id = long.Parse(e.Order); await t.Do("insert into till.locked (order_id, why, at) values (@id, @Why, @at) on conflict do nothing", new { id, e.Why, at });
        await t.Do("update till.orders set back_why = @Why where id = @id", new { id, e.Why });
    }
    static Task SetUnlock(Tx t, UnlockEntry e) => t.Do("update till.locked set judged = true where order_id = @id and why = any(@Why)", new { id = long.Parse(e.Order), e.Why });
}
