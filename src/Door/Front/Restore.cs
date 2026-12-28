using System.Text.Json;
using Online.Bans;
using Online.Communities;
using Online.Deletion;
using Online.Door;
using Online.Pass;
using Online.Seats;
using Online.Shell;
using Online.Travel;

namespace Online.Front;

/// <summary>What the acts in the journal of this program do when they are played again (SHELL-5).</summary>
public sealed class Restore(Accounts accounts, Places places, Cases cases, Forgetting forgetting, Trips trips, Bulk bulk) : IReplay
{
    long life;
    public string Acts => "bans, deletions, new communities, trips and orders to all cities";
    public async Task NewLife(Tx t, long life, bool lost) { this.life = life; await places.NewLife(t, life); }
    public async Task<string> Done(Tx t, bool lost) { await accounts.EndEverybody(t); await Codes.Restored(t); await t.OneClock(TimeSpan.Zero); if (lost) await forgetting.JournalLost(t); return "everybody logs in again, " + await Trips.Restored(t, lost); }
    public async Task Again(Tx t, Entry a)
    {
        T Of<T>() => a.Body.Deserialize<T>(JournalFile.Form)!;
        switch (a.Kind)
        {
            case "ban": await cases.Set(t, Of<BanEntry>()); break;
            case "free": await cases.Set(t, Of<FreeEntry>()); break;
            case "lock": await forgetting.Set(t, Of<LockEntry>()); break;
            case "stay": await forgetting.Set(t, Of<StayEntry>()); break;
            case "forget": await forgetting.Set(t, Of<ForgetEntry>()); break;
            case "key": await places.SetKey(t, Of<KeyEntry>()); break;
            case "close": await places.SetClosed(t, a.Body.GetProperty("community").GetGuid()); break;
            case "bulk": await bulk.Set(t, Of<BulkEntry>()); break;
            case "place": await bulk.Set(t, Of<PlaceEntry>()); break;
            case "buyer": await accounts.SetBuyer(t, Of<BuyerEntry>()); break;
            case "community": await places.Set(t, Of<CommunityEntry>(), life); break;
            case "trip" or "number" or "home" or "recall" or "life" or "end" or "word": await trips.Again(t, a, k => a.Body.Deserialize(k, JournalFile.Form)!); break;
            default: throw new InvalidOperationException($"the journal has an act this program does not know: {a.Kind}");
        }
    }
}
