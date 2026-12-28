using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;
using static Online.Shell.Web;

namespace Online.Front;

/// <summary>The way from a player to the till (TILL-13, 14). We look who he is, the till does the rest. Every question may be sent twice,
/// so a copy of the till that does not answer is left for the other one.</summary>
public sealed class TillLine : IDisposable
{
    readonly HttpClient http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(1), PooledConnectionLifetime = TimeSpan.FromMinutes(2), MaxConnectionsPerServer = 200 }) { Timeout = TimeSpan.FromSeconds(20) };
    readonly Uri[] all; int turn;
    public TillLine(DoorSettings set, KeyFolder keys)
    {
        all = [.. set.Till.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(a => new Uri(a))];
        if (all.Length > 0) http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Door " + Convert.ToHexString(KeyFile.Read(keys.Folder, "till.key")[0]));
    }
    public bool There => all.Length > 0;
    public async Task<(int Status, string Text, string? RetryAfter)> Ask(string path, string body, Guid account, string buyer, double seconds = 15)
    {
        if (!There) throw new Refuse(Refusals.SalesShut, 503) { RetryAfter = 3600 };
        var first = Interlocked.Increment(ref turn) & int.MaxValue;
        for (var i = 0; i < all.Length; i++)
            try
            {
                using var end = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));        // each copy its own: one that hangs does not use up the time of the other
                using var q = new HttpRequestMessage(HttpMethod.Post, new Uri(all[(first + i) % all.Length], path)) { Content = new StringContent(body, null, "application/json") };
                q.Headers.Add(Heads.Account, account.ToString()); if (buyer != "") q.Headers.Add(Heads.Buyer, Uri.EscapeDataString(buyer));
                using var a = await http.SendAsync(q, end.Token); var text = await a.Content.ReadAsStringAsync();
                if (a.StatusCode == HttpStatusCode.ServiceUnavailable && i + 1 < all.Length && JsonSerializer.Deserialize(text, Json.Default.No)?.Refusal is Refusals.Shut or Refusals.TryAgain) continue;      // it is just starting: the other one may be open
                return ((int)a.StatusCode, text, a.Headers.RetryAfter?.ToString());
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { }
        throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    }
    /// <summary>What he has and still owns. Without a till nobody can say.</summary>
    public async Task<(PurseThing[] Things, long Looks)> Things(Guid account)
    {
        if (!There) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 60 };
        var (status, text, _) = await Ask("/v1/purse", "{}", account, "", 5);
        return status == 200 && JsonSerializer.Deserialize(text, typeof(PurseAnswer), Json.Default) is PurseAnswer p ? (p.Things, p.Looks) : throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
    }
    /// <summary>Would he lose something? Coins, free, frozen or in a common purchase that is not whole, or an order that may be paid already although nobody told us.</summary>
    public async Task<bool> Owes(Guid account)
    {
        if (!There) return false;
        var (status, text, _) = await Ask("/v1/purse", "{}", account, "", 5);
        return status == 200 && JsonSerializer.Deserialize(text, typeof(PurseAnswer), Json.Default) is PurseAnswer p ? p.Coins > 0 || p.Frozen > 0 || p.Held > 0 || p.Orders.Any(o => o.State == "asked") : throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    }
    /// <summary>OUT-3: everything it took back after this number, as far as the page goes.</summary>
    public async Task<OutRow[]> After(long n)
    {
        var (status, text, _) = await Ask("/v1/out", JsonSerializer.Serialize(new OutAsk(n), typeof(OutAsk), Json.Default), Guid.Empty, "", 5);
        return status == 200 && JsonSerializer.Deserialize(text, typeof(OutAnswer), Json.Default) is OutAnswer a ? a.Rows : throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
    }
    public void Dispose() => http.Dispose();
}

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

static class Purse
{
    /// <summary>A number of our own for each city and person, added to what we count: two cities that lay theirs side by side find nothing equal.</summary>
    internal static long Elsewhere(KeyFolder keys, string what, Guid community, Guid person) => (long)(BinaryPrimitives.ReadUInt64BigEndian(HMACSHA256.HashData(keys.Hash, Encoding.UTF8.GetBytes($"{what}:{community}:{person}"))) >> 24);
    static readonly TimeSpan LooksLife = TimeSpan.FromDays(30);
    /// <summary>LOOKS-1: names nothing that somebody paid, nor when, nor a number that another community could compare.</summary>
    static LooksRow[] Rows(PurseThing[] things, byte[] key, Guid community) =>
        [.. things.GroupBy(x => x.Thing).Select(g => g.OrderBy(x => x.Since).ThenBy(x => x.Id, StringComparer.Ordinal).First()).Select(x => new LooksRow(Paper.Text(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"looks:{community}:{x.Id}"))[..16]), x.Thing)).OrderBy(r => r.Id, StringComparer.Ordinal)];

    /// <summary>What the till says about others, with their numbers in that community instead of their accounts. A yes that we cannot read goes to nobody.</summary>
    static async Task<IResult> Told<T>(HttpContext h, Caller me, string path, string body, string buyer) where T : class
    {
        var (status, text, after) = await h.Of<TillLine>().Ask(path, body, me.Account, buyer); if (after != null) h.Response.Headers.RetryAfter = after;
        if (status != 200) return Results.Text(text, "application/json", null, status);
        switch (JsonSerializer.Deserialize(text, typeof(T), Json.Default))
        {
            case ShareRow r: return Say((await Known(h, [r])).Single());
            case PurseAnswer p: return Say(p.Shares is { Length: > 0 } all ? p with { Shares = await Known(h, all) } : p);
            default: throw new InvalidOperationException("the till said something else to " + path);
        }
    }
    static async Task<ShareRow[]> Known(HttpContext h, ShareRow[] rows)
    {
        var names = new Dictionary<(string, string), string>();
        await Act(h, async t =>
        {
            foreach (var g in rows.GroupBy(r => r.Community)) foreach (var (account, person) in await h.Of<Passes>().As(t, Guid.Parse(g.Key), [.. g.SelectMany(r => r.Who).Select(w => Guid.Parse(w.Who!)).Distinct()])) names[(g.Key, account.ToString())] = person.ToString();
            return 0;
        });
        return [.. rows.Select(r => r with { Who = [.. r.Who.Select(w => w with { Who = names.GetValueOrDefault((r.Community, w.Who!)) })] })];
    }

    public static void Map(WebApplication app, Func<HttpContext, Task<Caller>> who)
    {
        app.MapPost("/v1/looks", async (HttpContext h) =>
        {
            var me = await who(h); var ask = await Body<LooksAsk>(h); if (!Guid.TryParse(ask.Community, out var community)) throw new Refuse(Refusals.BadRequest);
            // the time first: what was taken back before it is in no statement with this number or a higher one
            var (person, now, knows) = await Act(h, async t =>
            {
                await h.Of<Accounts>().Hold(t, me); if (!(await h.Of<Passes>().As(t, community, [me.Account])).TryGetValue(me.Account, out var p)) throw new Refuse(Refusals.NotYours, 403);
                await TripRequests.Time(h, t); return (p, t.Now, await h.Of<Places>().KnowsLooks(t, community));        // one clock for all copies of the door: a later one is never lower
            });
            var (things, looks) = await h.Of<TillLine>().Things(me.Account); var rows = Rows(knows ? things : [], h.Of<KeyFolder>().Hash, community); var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero); var until = day + LooksLife;
            // two cities that lay their statements side by side find no moment that is the same, only the day, and a number that starts elsewhere for each
            var number = now.ToUnixTimeMilliseconds() + Elsewhere(h.Of<KeyFolder>(), "looks-number", community, person); var taken = looks + Elsewhere(h.Of<KeyFolder>(), "looks-taken", community, person);
            var (keys, text) = h.Of<Signers>().Both(Kinds.Looks, JsonSerializer.SerializeToUtf8Bytes(new LooksBody(h.Of<DoorSettings>().World, community.ToString(), number, day.ToUnixTimeSeconds(), until.ToUnixTimeSeconds(), person.ToString(), rows, taken), Json.Default.LooksBody));
            return Say(new LooksAnswer(keys, text, until));
        }).WithMetadata(new May(Who.Player, "/v1/looks"));

        // SHARE-7: the player names people as his community knows them, and hears of them the same way: the till alone knows accounts
        app.MapPost("/v1/purse/share/open", async (HttpContext h) =>
        {
            var me = await who(h); var a = await Body<ShareOpenAsk>(h);
            // first whether he may at all, then what he asks: a banned one hears that he is banned
            var (community, others, buyer) = await Act(h, async t =>
            {
                await h.Of<Accounts>().Hold(t, me); if (!Guid.TryParse(a.Community, out var community) || a.People is not { Length: > 0 and < 8 }) throw new Refuse(Refusals.BadRequest);
                Guid[] people = [.. a.People.Select(p => Guid.TryParse(p, out var g) ? g : throw new Refuse(Refusals.BadRequest))]; if (!(await h.Of<Passes>().As(t, community, [me.Account])).ContainsKey(me.Account)) throw new Refuse(Refusals.NotYours, 403);
                var known = await h.Of<Passes>().Who(t, community, people); return (community, people.Select(p => known.TryGetValue(p, out var x) ? x.ToString() : throw new Refuse(Refusals.NoSuchAccount, 404)).ToArray(), await h.Of<Accounts>().Named(t, me.Account));
            });
            return await Told<ShareRow>(h, me, "/v1/purse/share/open", JsonSerializer.Serialize(new TillShareAsk(a.Request, community.ToString(), a.Thing, a.Most, others), Json.Default.TillShareAsk), buyer);
        }).WithMetadata(new May(Who.Player, "/v1/purse/share/open"));
        foreach (var path in new[] { "/v1/purse/share/join", "/v1/purse/share/leave", "/v1/purse/share/close", "/v1/purse" })
            app.MapPost(path, async (HttpContext h) =>
            {
                var me = await who(h); using var r = new StreamReader(h.Request.Body); var body = await r.ReadToEndAsync(h.RequestAborted);
                var buyer = await Act(h, async t => { await h.Of<Accounts>().Hold(t, me); return path == "/v1/purse/share/join" ? await h.Of<Accounts>().Named(t, me.Account) : ""; });
                return path == "/v1/purse" ? await Told<PurseAnswer>(h, me, path, body, buyer) : await Told<ShareRow>(h, me, path, body, buyer);
            }).WithMetadata(new May(Who.Player, path));

        // TILL-20: before staff give him coins: his number is written down here, then the till may
        app.MapPost("/staff/known", async (HttpContext h) =>
        {
            Requests.CheckStaff(h); var a = await Body<StaffAsk>(h); if (!Guid.TryParse(a.Account, out var id)) throw new Refuse(Refusals.BadRequest);
            await Safely(h, async t => await h.Of<Accounts>().Take(t, id) != null && await h.Of<Accounts>().Lasts(t, id) != null ? 0 : throw new Refuse(Refusals.NoSuchAccount, 404));
            var (status, _, _) = await h.Of<TillLine>().Ask("/v1/known", "{}", id, ""); return status == 200 ? Say(new Yes()) : throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
        }).WithMetadata(new May(Who.Staff, "/staff/known"));

        foreach (var (path, buys) in new[] { ("/v1/purse/wares", false), ("/v1/purse/buy", true), ("/v1/purse/finish", false), ("/v1/purse/spend", false), ("/v1/purse/give-back", false), ("/v1/purse/seen", false) })
            app.MapPost(path, async (HttpContext h) =>
            {
                var me = await who(h); using var r = new StreamReader(h.Request.Body); var body = await r.ReadToEndAsync(h.RequestAborted);
                // the journal first: whoever pays keeps his number, also if a restore forgets his account
                var (buyer, order) = buys ? await Safely(h, async t => { await h.Of<Accounts>().Hold(t, me); return (await h.Of<Accounts>().Buyer(t, me.Account), await h.Of<Accounts>().Orders(t, me.Account)); })
                    : await Act(h, async t => { await h.Of<Accounts>().Hold(t, me); return (path == "/v1/purse/wares" ? await h.Of<Accounts>().Named(t, me.Account) : "", Guid.Empty); });
                var (status, text, after) = await h.Of<TillLine>().Ask(path, body, me.Account, buyer);
                if (buys) await Act(h, async t => { await h.Of<Accounts>().Ordered(t, order); return 0; });
                if (after != null) h.Response.Headers.RetryAfter = after;
                return Results.Text(text, "application/json", null, status);
            }).WithMetadata(path == "/v1/purse/give-back" ? [new May(Who.Player, path), LongList] : [new May(Who.Player, path)]);
    }
}
