using System.Text.Json;
using Online.Bans;
using Online.Communities;
using Online.Deletion;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Front;

/// <summary>What the acts in the journal of this program do when they are played again (SHELL-5).</summary>
public sealed class Restore(Accounts accounts, Places places, Passes passes, Cases cases, Forgetting forgetting) : IReplay
{
    public string Acts => "bans and deletions";
    public async Task NewLife(Tx t, long life) { await places.NewLife(t, life); await passes.Find(t); }
    public async Task<string> Done(Tx t) { await accounts.EndEverybody(t); return "everybody logs in again"; }
    public async Task Again(Tx t, Entry a)
    {
        T Of<T>() => a.Body.Deserialize<T>(JournalFile.Form)!;
        switch (a.Kind)
        {
            case "ban": await cases.Set(t, Of<BanEntry>()); break;
            case "free": await cases.Set(t, Of<FreeEntry>()); break;
            case "forget": await forgetting.Set(t, Of<ForgetEntry>()); break;
            case "key": await places.SetKey(t, a.Body.GetProperty("community").GetGuid(), a.Body.GetProperty("hash").GetBytesFromBase64()); break;
            case "close": await places.SetClosed(t, a.Body.GetProperty("community").GetGuid()); break;
            case "withdraw": await passes.SetWithdrawn(t, a.Body.GetProperty("kid").GetString()!); break;
            case "buyer": await accounts.SetBuyer(t, Of<BuyerEntry>()); break;
            default: throw new InvalidOperationException($"the journal has an act this program does not know: {a.Kind}");
        }
    }
}
