using Online.Shell;

namespace Online.Till;

public sealed record SeenEntry(Guid Account, string[] Nos);

// What waits until he has seen it (TILL-21)
public sealed partial class Books
{
    static async Task SetSeen(Tx t, SeenEntry e) { await Hold(t, e.Account); await t.Do("delete from till.waits where account = @Account and why || ':' || lot = any(@Nos)", e); }
}
