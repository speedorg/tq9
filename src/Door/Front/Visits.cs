using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Door;
using Online.Shell;

namespace Online.Front;

/// <summary>TILL-20: a day with a pass brings coins. First the line that keeps his number, in the file too, then the till; whatever it answers is final, and silence means the same question again.</summary>
sealed class Visits(Work work, Gate gate, TillLine till, Accounts accounts, DoorSettings set, ILogger<Visits> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!till.There || set.VisitCoins <= 0) return;
        while (!stop.IsCancellationRequested)
        {
            try { while (gate.Open && await Round(stop)) { } }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or InvalidOperationException or Refuse) { log.LogWarning("visits: {Why}", e.Message); }
            try { await Task.Delay(gate.Open ? 1000 : 200, stop); } catch (OperationCanceledException) { return; }
        }
    }
    async Task<bool> Round(CancellationToken stop)
    {
        var rows = await work.In(async t => { await gate.Same(t); return await accounts.Visits(t); }, stop: stop);
        foreach (var (account, day, coins) in rows)
        {
            Guid? mine = null; var kept = await work.In(async t => { await gate.Same(t); var is_there = await accounts.Take(t, account) != null && await accounts.Lasts(t, account) != null; mine = t.Entry; return is_there; }, stop: stop);
            if (!kept) continue;                                             // his days go with him; and one whom a restore forgot comes back first
            if (!await gate.Push(mine)) return false;
            var (status, _, _) = await till.Ask("/v1/found", JsonSerializer.Serialize(new FoundAsk($"visit:{day:yyyy-MM-dd}", coins), typeof(FoundAsk), Json.Default), account, "", 5);
            if (status is 200 or 400 or 409) await work.In(async t => { await gate.Same(t); await accounts.Told(t, account, day); return 0; }, stop: stop);
        }
        return rows.Count > 0;
    }
}
