using System.Text.Json;
using Online.Bans;
using Online.Communities;
using Online.Deletion;
using Online.Door;
using Online.Pass;
using Online.Shell;
using Online.Travel;

namespace Online.Front;

/// <summary>What the acts in the journal of this program do when they are played again (SHELL-5).</summary>
public sealed class Restore(Accounts accounts, Places places, Passes passes, Cases cases, Forgetting forgetting, Trips trips) : IReplay
{
    long life;
    public string Acts => "bans, deletions, new communities and trips";
    public async Task NewLife(Tx t, long life) { this.life = life; await places.NewLife(t, life); await passes.Find(t); }
    public async Task<string> Done(Tx t, bool lost) { await accounts.EndEverybody(t); await t.OneClock(TimeSpan.Zero); return "everybody logs in again, " + await Trips.Restored(t, lost, life); }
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
            case "community": await places.Set(t, Of<CommunityEntry>(), life); break;
            case "trip" or "home" or "recall" or "life": await trips.Again(t, a, k => a.Body.Deserialize(k, JournalFile.Form)!); break;
            default: throw new InvalidOperationException($"the journal has an act this program does not know: {a.Kind}");
        }
    }
}
