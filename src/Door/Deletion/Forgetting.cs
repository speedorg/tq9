using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Deletion;

public sealed record ForgetEntry(Guid Account, byte[][] Hashes, DateTimeOffset Keep);

/// <summary>The only place that knows every module. A new module adds one line here.</summary>
public sealed class Forgetting(Accounts accounts, Places places, Passes passes, Cases cases)
{
    /// <summary>The account must be held alone by the caller. False = he is gone already: yes again (DEL-4).</summary>
    public async Task<bool> Forget(Tx t, Guid account)
    {
        if (await accounts.Take(t, account) == null) return false;
        if (await places.LivingOf(t, account) is { Count: > 0 } own) throw new Refuse(Refusals.OwnsCommunity, 409) { Which = own.ToArray() };
        var e = new ForgetEntry(account, (await accounts.Hashes(t, account)).ToArray(), t.Now + Accounts.KeepAfterDeletion);
        await t.Journal("forget", e); await Set(t, e); return true;
    }
    public async Task Set(Tx t, ForgetEntry e)
    {
        await passes.Tell(t, e.Account, NewsKinds.Gone, null);
        await passes.Forget(t, e.Account);
        await accounts.Forget(t, e.Account, e.Hashes, e.Keep, await cases.Forget(t, e.Account));
    }
}
