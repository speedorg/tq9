using Npgsql;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Front;

/// <summary>OUT: what the till took back is told to every city that knows him. By itself and not among the other rounds, so that a slow till holds up nothing else.</summary>
sealed class Changes(Work work, Gate gate, TillLine till, Places places, Accounts accounts, Passes passes, KeyFolder keys, ILogger<Changes> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!till.There) return;
        while (!stop.IsCancellationRequested)
        {
            try { while (gate.Open && await Round(stop)) { } }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or InvalidOperationException or Refuse) { log.LogWarning("changes: {Why}", e.Message); }
            try { await Task.Delay(gate.Open ? 5000 : 200, stop); } catch (OperationCanceledException) { return; }
        }
    }
    async Task<bool> Round(CancellationToken stop)
    {
        var mark = await work.In(async t => { await gate.Same(t); return await places.Mark(t); }, stop: stop); var rows = await till.After(mark);
        foreach (var r in rows)
            await work.In(async t =>
            {
                await gate.Same(t); if (!await places.Moved(t, r.N)) return 0;         // OUT-4: the mark and the news in one act
                var account = Guid.Parse(r.Account); await accounts.Take(t, account);       // whoever gets a card now is seen here, or asks the till after this
                foreach (var (community, person) in await passes.CardsOf(t, account)) await places.Tell(t, community, NewsKinds.LooksChanged, person, null, taken: r.Looks + Purse.Elsewhere(keys, "looks-taken", community, person));
                return 0;
            }, stop: stop);
        return rows.Length > 0;
    }
}
