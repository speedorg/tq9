using System.Collections.Concurrent;
using System.Diagnostics;
using Online.Contract;

namespace Online.Kit;

/// <summary>Sends at a fixed rate whether answers come or not, and counts from the moment a request was due: a slow backend cannot hide by slowing the sender.</summary>
public static class Load
{
    public sealed record Result(string What, double Asked, double Done, int Good, Dictionary<string, int> Bad, double P50, double P95, double P99, double Max)
    {
        public override string ToString() => $"{What,-10} asked {Asked,6:0}/s  answered {Done,6:0}/s  yes {Good}  no {Bad.Values.Sum()}{string.Concat(Bad.OrderByDescending(b => b.Value).Take(4).Select(b => $" [{b.Key} {b.Value}]"))}  p50 {P50:0.0}  p95 {P95:0.0}  p99 {P99:0.0}  max {Max:0} ms";
    }
    // Windows wakes a sleeper only every 15 ms unless asked; those would be counted as the backend's
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    public static async Task<Result> Run(string what, double rate, int seconds, Func<int, Task<string?>> one)
    {
        if (OperatingSystem.IsWindows()) _ = timeBeginPeriod(1);
        var took = new ConcurrentBag<double>(); var bad = new ConcurrentDictionary<string, int>(); var all = (int)(rate * seconds); var running = new List<Task>(all); var clock = Stopwatch.StartNew(); var good = 0;
        for (var i = 0; i < all;)
        {
            for (var due = (int)Math.Min(all, clock.Elapsed.TotalSeconds * rate + 1); i < due; i++) { var n = i; running.Add(Task.Run(() => One(n))); }
            await Task.Delay(1);
        }
        await Task.WhenAll(running);
        async Task One(int n)
        {
            string? no; try { no = await one(n); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException) { no = e.GetType().Name + " " + e.Message.Split('\n')[0]; }
            took.Add(clock.Elapsed.TotalMilliseconds - n * 1000.0 / rate);
            if (no == null) Interlocked.Increment(ref good); else bad.AddOrUpdate(no, 1, (_, x) => x + 1);
        }
        var s = took.Order().ToArray(); double P(double p) => s.Length == 0 ? 0 : s[Math.Min(s.Length - 1, (int)(p * s.Length))];
        return new(what, rate, all / clock.Elapsed.TotalSeconds, good, bad.ToDictionary(), P(.5), P(.95), P(.99), s.Length == 0 ? 0 : s[^1]);
    }

    /// <summary>login = number + ticket + tokens (two requests); known = the same with people who exist; refresh; servers; pass; alive; purse; spend = a thing for one coin; buy = order, his yes, finish (three requests).</summary>
    public static async Task<Result> Of(Client c, string what, double rate, int seconds, Shopping? t = null)
    {
        var run = Guid.NewGuid().ToString("N")[..8];
        switch (what)
        {
            case "login": return await Run(what, rate, seconds, async n => (await c.TryEnter(new Person($"{run}-{n}"))).Refusal);
            case "known": { var p = await People(c, run, 500); return await Run(what, rate, seconds, async n => (await c.TryEnter(new Person(p[n % 500].Login))).Refusal); }
            case "refresh":
            {
                var p = await People(c, run, (int)Math.Min(4000, rate * seconds)); var free = new ConcurrentQueue<Person>(p);
                return await Run(what, rate, seconds, async _ => { if (!free.TryDequeue(out var x)) return "sender has nobody left"; var a = Client.Keep(x, await c.Again(x.Refresh)); if (a.No == null) free.Enqueue(x); return a.Refusal; });
            }
            case "servers": return await Run(what, rate, seconds, async _ => (await c.Get<string>("/v1/servers")).Refusal);
            case "me": { var p = await People(c, run, 500); return await Run(what, rate, seconds, async n => (await c.Me(p[n % 500])).Refusal); }
            case "pass":
            {
                var p = await People(c, run, 500); var city = await c.NewCity(p[0]); foreach (var x in p) x.PublicKey(city.Id);
                return await Run(what, rate, seconds, async n => (await c.Pass(p[n % 500], city.Id)).Refusal);
            }
            case "alive":
            {
                var p = await People(c, run, 200); var cities = new List<City>(); foreach (var x in p) for (var i = 0; i < 3; i++) cities.Add(await c.NewCity(x, $"City {run} {cities.Count}"));
                return await Run(what, rate, seconds, async n => (await cities[n % cities.Count].Alive(7777, n % 64)).Refusal);
            }
            case "purse" or "spend" when t != null:
            {
                var p = await People(c, run, 500); await Parallel.ForEachAsync(p, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (x, stop) => _ = (await t.Gift(new GiftAsk(Guid.NewGuid().ToString(), (await c.Me(x)).Ok.Account, 40_000, "load", "load"))).Ok);
                return await Run(what, rate, seconds, async n => what == "purse" ? (await c.As<PurseAnswer>(p[n % 500], "/v1/purse")).Refusal : (await c.As<SpendAnswer>(p[n % 500], "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), "pin", 1))).Refusal);
            }
            case "buy" when t != null:
            {
                var p = await People(c, run, 500);
                return await Run(what, rate, seconds, async n =>
                {
                    var a = await c.As<OrderAnswer>(p[n % 500], "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), 500, "EUR", 500)); if (a.Value is not { } o) return a.Refusal;
                    await t.Agree(o.Order); var b = await c.As<OrderAnswer>(p[n % 500], "/v1/purse/finish", new OrderAsk(o.Order)); return b.Refusal ?? (b.Value!.State == "paid" ? null : b.Value.State);
                });
            }
            default: throw new ArgumentException("load knows: login known refresh servers me pass alive purse spend buy");
        }
    }
    static async Task<Person[]> People(Client c, string run, int n)
    {
        var all = new Person[n];
        await Parallel.ForAsync(0, n, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, stop) => { all[i] = new Person($"{run}-p{i}"); _ = (await c.TryEnter(all[i])).Ok; });
        return all;
    }
}
