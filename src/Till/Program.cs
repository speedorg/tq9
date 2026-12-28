using Npgsql;
using Online.Contract;
using Online.Shell;
using Online.Till;
using static Online.Shell.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Till                             serves the door and the staff; nobody else reaches it
// Till open [--journal-is-lost]    opens after a restore
TillKeys keys = null!;
if (Web.Begin<TillSettings>((_, x) =>
{
    var k = KeyFile.Read(x.Keys, TillKeys.Names); keys = new(k[0], k[1], k[2]);
    if (x.Address != "127.0.0.1") throw new InvalidOperationException("the till is only reached from inside: Address stays 127.0.0.1");
    if (!x.Real && !Uri.TryCreate(x.Shop, UriKind.Absolute, out Uri? _)) throw new InvalidOperationException("Shop is not an address");
}) is not var (b, set)) return 3;
b.Common(set, "till", opening: args is ["open", ..]);
b.Services.AddSingleton(set).AddSingleton(keys).AddSingleton<Books>().AddSingleton<IReplay, Replay>().AddSingleton<Opening>().AddSingleton<Counter>().AddHostedService<Rounds>();
b.Services.AddSingleton<IShop>(set.Real ? new NoShop() : new PretendShop(set, keys.Shop));
var app = b.Build();
if (args is ["open", ..])
{
    var said = await app.Services.GetRequiredService<Opening>().Open(args.Contains("--journal-is-lost"));
    Console.WriteLine(said); return said.StartsWith("open") ? 0 : 4;
}
if (set.Port == 0 || set.StaffPort == 0) return Refused("Port or StaffPort is not set");
app.Use((h, n) => Outer(h, n));
app.UseRouting();
Requests.Map(app, set);
await Serve(app, set);
return 0;

/// <summary>Who may send what. The door says for whom, and we believe only the door (TILL-13).</summary>
static class Requests
{
    static RouteHandlerBuilder Door<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Guid, TAsk, Task<TAnswer>> act) => app.MapPost(path, async (HttpContext h) =>
    {
        Inside(h, h.Of<TillSettings>().Port, "Door", h.Of<TillKeys>().Door);
        if (!Guid.TryParse(h.Request.Headers[Heads.Account], out var who)) throw new Refuse(Refusals.BadRequest);
        return Say(await act(h, who, typeof(TAsk) == typeof(Yes) ? (TAsk)(object)new Yes() : await Body<TAsk>(h)));
    });
    static void Staff<TAsk, TAnswer>(this WebApplication app, string path, Func<HttpContext, Tx, TAsk, Task<TAnswer>> act, Func<HttpContext, TAsk, Task>? first = null) => app.MapPost(path, async (HttpContext h) =>
    {
        Inside(h, h.Of<TillSettings>().StaffPort, "Staff", h.Of<TillKeys>().Staff); var ask = await Body<TAsk>(h); if (first != null) await first(h, ask); return Say(await Safely(h, t => act(h, t, ask)));
    });
    static Guid Id(string? s) => Guid.TryParse(s, out var g) ? g : throw new Refuse(Refusals.BadRequest);
    static Guid Common(string? s) => Guid.TryParse(s, out var g) ? g : throw new Refuse(s == null ? Refusals.BadRequest : Refusals.NotInvited, s == null ? 400 : 403);
    static async Task<Buyer> Lives(HttpContext h) { try { return await h.Of<IShop>().Who(BuyerName(h)); } catch (ShopAway) { throw Away; } }
    static long Order(string? s) => long.TryParse(s, out var n) && n > 0 ? n : throw new Refuse(Refusals.NoSuchOrder, 404);
    static string Short(string? s, int most = 40) => s is { Length: > 0 } && s.Length <= most ? s : throw new Refuse(Refusals.BadRequest);
    static string BuyerName(HttpContext h) => Short(Uri.UnescapeDataString(h.Request.Headers[Heads.Buyer].ToString()), 100);
    static Refuse Away => new(Refusals.ShopAway, 503) { RetryAfter = 5 };

    public static void Map(WebApplication app, TillSettings set)
    {
        app.MapGet("/v1/well", (Gate g) => Say(new WellAnswer(g.Open, g.Life, set.Copy)));
        app.Door<Yes, WaresAnswer>("/v1/purse/wares", async (h, _, _) =>
        {
            Buyer? buyer = null; try { buyer = await h.Of<IShop>().Who(BuyerName(h)); } catch (ShopAway) { }           // the things can be looked at all the same
            return await Act(h, t => h.Of<Books>().Wares(t, buyer));
        });
        app.Door<Yes, PurseAnswer>("/v1/purse", (h, who, _) => Act(h, t => h.Of<Books>().Purse(t, who), picture: true));
        app.Door<BuyAsk, OrderAnswer>("/v1/purse/buy", async (h, who, a) =>
        {
            var buyer = BuyerName(h); var request = Id(a.Request); var currency = Short(a.Currency, 3);
            // who he is at the shop, asked before each new order and never while we hold the database
            Buyer? his = null; if (await Act(h, t => Books.Had(t, who, request, a.Coins, currency, a.Cents)) == null) try { his = await h.Of<IShop>().Who(buyer); } catch (ShopAway) { throw Away; }
            var o = await Safely(h, t => h.Of<Books>().Buy(t, who, request, a.Coins, currency, a.Cents, his, h.Of<Gate>().Life));       // in the file too, before the shop hears of it
            if (o.State != "asked") return new(o.Id.ToString(), o.State);
            try { await h.Of<IShop>().Begin(o.Id, buyer, o.Coins, o.Currency, o.Cents); } catch (ShopAway) { throw Away; }            // he asks again with the same number
            return new(o.Id.ToString(), o.State);
        });
        // he said yes in the window of the shop; now the money is taken
        app.Door<OrderAsk, OrderAnswer>("/v1/purse/finish", async (h, who, a) =>
        {
            var id = Order(a.Order); var (state, salesOpen, young, locked, closed) = await Safely(h, async t => (await Books.StateOf(t, id, who), await Books.SalesOpen(t), await t.One<bool>("select made > @from from till.orders where id = @id", new { id, from = t.Now.AddHours(-23) }), await Books.LockedFor(t, id), await Books.ClosedFor(t, id)));
            if (state is "paid" or "back") return new(a.Order, state);
            var shop = h.Of<IShop>();
            // an order given up counts no longer against his limit, so it is not charged any more, only asked about. Else: perhaps the call worked, we ask what is true
            // After a day it is given up; so nothing is charged in the hour before, and a slow charge is heard of in time.
            // While the sales are shut no new money is taken, only what is true already is heard
            if (state != "failed" && salesOpen && young && !locked && !closed) try { await shop.Charge(id); } catch (ShopAway) { }
            try { await h.Of<Counter>().Look(id); } catch (ShopAway) { throw Away; }
            state = await Safely(h, t => Books.StateOf(t, id, who));
            if (state == "asked" && locked) throw new Refuse(Refusals.BuyingLocked, 409);
            if (state == "asked" && closed) throw new Refuse(Refusals.ClosedHere, 409);
            return state != "asked" || salesOpen ? new(a.Order, state) : throw new Refuse(Refusals.SalesShut, 503) { RetryAfter = 60 };
        });
        app.Door<SpendAsk, SpendAnswer>("/v1/purse/spend", (h, who, a) => { var request = Id(a.Request); var thing = Short(a.Thing); return Safely(h, t => h.Of<Books>().Spend(t, who, request, thing, a.Most)); });
        // SHARE: where he lives is asked before each new share, as before each order (TILL-24)
        app.Door<TillShareAsk, ShareRow>("/v1/purse/share/open", async (h, who, a) =>
        {
            var (request, place, thing) = (Id(a.Request), Id(a.Place), Short(a.Thing)); Guid[] others = [.. (a.Accounts is { Length: > 0 and < 8 } ? a.Accounts : throw new Refuse(Refusals.BadRequest)).Select(Id)];
            var his = await Act(h, t => Books.HadOpened(t, who, request, thing, place, others)) == null ? await Lives(h) : null;
            return await Safely(h, t => h.Of<Books>().Open(t, who, request, thing, a.Most, place, others, his));
        });
        app.Door<ShareJoinAsk, ShareRow>("/v1/purse/share/join", async (h, who, a) =>
        {
            var (request, id) = (Id(a.Request), Common(a.Id)); var his = await Act(h, t => Books.HadJoined(t, who, request, id)) == null ? await Lives(h) : null;
            return await Safely(h, t => h.Of<Books>().Join(t, who, request, id, a.Most, his));
        });
        app.Door<ShareLeaveAsk, ShareRow>("/v1/purse/share/leave", (h, who, a) => { var share = Common(a.Share); return Safely(h, t => Books.Leave(t, who, share)); });
        app.Door<ShareCloseAsk, ShareRow>("/v1/purse/share/close", (h, who, a) => { var id = Common(a.Id); return Safely(h, t => Books.Close(t, who, id)); });
        app.Door<GiveBackAsk, OrderAnswer>("/v1/purse/give-back", async (h, who, a) =>
        {
            var id = Order(a.Order); await Safely(h, async t => { await h.Of<Books>().Wish(t, id, who, null, ends: a.Ends); return 0; });
            try { await h.Of<Counter>().Settle(id); } catch (ShopAway) { }        // the wish stands and is carried on without him
            return await Safely(h, t => Books.Answer(t, id, who));
        }).WithMetadata(LongList);

        app.Door<SeenAsk, Yes>("/v1/purse/seen", (h, who, a) => Safely(h, t => Books.Seen(t, who, a.Nos)));
        app.Door<Yes, Yes>("/v1/known", (h, who, _) => Act(h, t => Books.Known(t, who)));
        app.Door<FoundAsk, OrderAnswer>("/v1/found", async (h, who, a) => new(await Safely(h, t => h.Of<Books>().Found(t, who, a.Reason ?? "", a.Coins, h.Of<Gate>().Life)), "found"));
        app.Door<OutAsk, OutAnswer>("/v1/out", (h, _, a) => Act(h, t => Books.Out(t, a.After)));

        app.Staff<GiftAsk, OrderAnswer>("/staff/till/gift", async (h, t, a) => new(await h.Of<Books>().Gift(t, Id(a.Account), Id(a.Request), a.Coins, Short(a.By), Short(a.Reason, 200), h.Of<Gate>().Life), "given"));
        app.Staff<StaffOrderAsk, Yes>("/staff/till/give-back", async (h, t, a) => { await h.Of<Books>().Wish(t, Order(a.Order), null, Short(a.By), Id(a.Request)); return new(); });
        // what he saw may be old: the shop is asked first, then the sums are compared
        app.Staff<ReleaseAsk, Yes>("/staff/till/release", first: async (h, a) => { try { await h.Of<Counter>().BeforeRelease(Order(a.Order), Id(a.Request)); } catch (ShopAway) { throw Away; } }, act: async (h, t, a) => { await h.Of<Books>().Release(t, Order(a.Order), a.Back, a.Doubts ?? [], Short(a.By), Id(a.Request)); return new(); });
        app.Staff<UnlockAsk, Yes>("/staff/till/unlock", async (h, t, a) => { await h.Of<Books>().Unlock(t, Order(a.Order), a.Why ?? [], Short(a.By), Id(a.Request)); return new(); });
        app.Staff<LetAsk, Yes>("/staff/till/let", async (h, t, a) => { await Books.Let(t, Short(a.By), Id(a.Request)); return new(); });
        app.Staff<SalesAsk, Yes>("/staff/till/sales", async (h, t, a) => { await Books.Sales(t, a.Open, Short(a.By), Id(a.Request)); return new(); });
        app.Staff<ShutAsk, Yes>("/staff/till/shut", async (h, t, a) => { await Books.Shut(t, new(Short(a.What), Short(a.Name), a.Shut, Short(a.By), Short(a.Reason, 200)), Id(a.Request)); return new(); });
        app.Staff<SumsAsk, SumsAnswer>("/staff/till/sums", (h, t, a) => Books.Sums(t, a.Month));
        app.Staff<Yes, TillAnswer>("/staff/till", (h, t, _) => Books.State(t));
        if (!set.Real) app.MapPost("/staff/clock", (HttpContext h, int seconds) => { Inside(h, set.StaffPort, "Staff", h.Of<TillKeys>().Staff); ((Clock)h.Of<TimeProvider>()).Move(TimeSpan.FromSeconds(seconds)); return Say(new Yes()); });
    }
}

/// <summary>Asks the shop and writes down what it says. Never holds a connection of the database while the shop thinks.</summary>
public sealed class Counter(Work work, Gate gate, IShop shop, Books books, TillSettings set, ILogger<Counter> log)
{
    Task<T> In<T>(Func<Tx, Task<T>> act, CancellationToken stop = default) => work.In(async t => { await gate.Same(t); return await act(t); }, stop: stop);
    public async Task<bool> Look(long id) => await Hear(await shop.Ask(id));
    public Task<bool> Hear(ShopOrder said) => In(t => books.Hear(t, said));
    /// <summary>TILL-10: nothing is freed unless the shop's word fits. An order we do not know is no question for the shop, and a release that is done needs none.</summary>
    public async Task BeforeRelease(long id, Guid request)
    {
        if (!await In(t => t.One<bool>("select exists (select from till.lot where id = @id and bought)", new { id }))) throw new Refuse(Refusals.NoSuchOrder, 404);
        if (!await In(t => t.Did(request, "free", "order", id.ToString())) && !await Look(id)) throw new Refuse(Refusals.Frozen, 409);
    }

    /// <summary>TILL-7: carries out a wish. The call goes out only when the wish is in the journal; silence means the same call again, later.</summary>
    public async Task Settle(long id)
    {
        if (await In(t => t.One<int?>("select wishes from till.lot where id = @id and hold = 'wish'", new { id })) is not { } wish || !await gate.Push()) { await Look(id); return; }
        // the bank may have been faster: money that went back already is not asked for a second time. And never another sum than ours
        // a part that went back is written down first, so a "no" never frees coins past a person
        var now = await shop.Ask(id); if (!await Hear(now) || now.State == "back") return;
        var taken = await shop.PayBack(id); var said = await shop.Ask(id); var fits = await Hear(said);
        if (fits && !taken && said.State is ("charged" or "part")) await In(async t => { await books.Deny(t, id, wish); return 0; });
    }

    public const int AtOnce = 5;
    /// <summary>What is due: orders without an answer and wishes. Taking one moves its next time on, so two copies never do the same, and one that dies loses nothing.</summary>
    public Task<List<long>> Due(CancellationToken stop) => In(t => t.Many<long>("""
        update till.orders set asks = asks + 1, ask_at = @Now + make_interval(secs => least(3600, greatest(@one, 2 ^ least(asks, 12))))
        where id in (select id from till.orders where ask_at <= @Now order by ask_at limit @AtOnce for update skip locked) returning id
        """, new { t.Now, AtOnce, one = set.ShopSeconds * 4 }), stop);          // no more than are worked on at once, and not again before three silent calls and a bit are over

    /// <summary>One line nobody can book must not hide the lines after it. A database that is away is no such line: then the whole report is read again.</summary>
    async Task HearOne(ShopOrder o)
    {
        // first as it was said: what we cannot book must still stand in the shop's sums
        foreach (var act in new Func<Task>[] { () => In(async t => { await Books.Note(t, o); return 0; }), () => Hear(o) })
            try { await act(); }
            catch (Exception e) when (e is PostgresException { SqlState: ['2', '2' or '3', ..] } or not (NpgsqlException or TimeoutException or Refuse or OperationCanceledException or IOException)) { log.LogError(e, "SHOP REPORT: this line cannot be booked: {Order} {State}", o.Order, o.State); }
    }

    public static readonly TimeSpan Long = TimeSpan.FromDays(7);
    const int Page = 500, Largest = 64_000, Least = 50;
    /// <summary>TILL-4, 15: the shop's own report, read again and again with an overlap: it finds what no question of ours finds. A short page is not its end: that is only an empty answer from behind the last moment.</summary>
    public async Task Report(TimeSpan overlap, CancellationToken stop)
    {
        // read on by the clock of the shop: what it told last is where we go on, but never from a time that has not come yet
        var (last, was, deaf) = await In(t => t.One<(DateTimeOffset, DateTimeOffset?, bool)>("select coalesce(report_to, @from), stuck, heard is null from till.sales", new { from = t.Now.AddDays(-30) }), stop);
        var since = last - overlap; var most = Page; var seen = last; DateTimeOffset? stuck = null; var blind = false;
        if ((deaf || overlap >= Long) && was < since) since = was.Value;     // the hole of a reading before must be read again, or this one would look whole; while we sell, the long reading does it
        var looked = was == null || since <= was;       // only who began before the hole may say that it is closed
        HashSet<ShopOrder> at = [];                     // the lines of the moment "since" that this reading has heard. Never compared with our books: they may know a line that hides one they do not know
        while (true)
        {
            stop.ThrowIfCancellationRequested();        // half a reading is none
            var got = await shop.Report(since, most); foreach (var o in got) { await HearOne(o); if (o.At > seen) seen = o.At; }
            var far = got.Length == 0 ? default : got.Max(o => o.At);
            if (far > since) { since = far; at = [.. got.Where(o => o.At == far)]; most = Page; continue; }
            var more = false; foreach (var o in got) more |= at.Add(o);
            if (more) continue;
            // nothing but one moment, and nothing new in it. Did the shop show all of it?
            if (got.Length >= most && most < Largest) { most *= 2; continue; }
            if (got.Length >= Least) stuck ??= since;
            if (far < since) { if (got.Length > 0) { blind = true; stuck ??= since; } break; }      // empty: the end. Only lines without a time: nobody knows what comes after them
            if (since == DateTimeOffset.MaxValue) break;
            since = since.AddTicks(1); at = []; most = Page;
        }
        if (stuck is { } s) { log.LogWarning("SHOP REPORT: more at {Moment} than the shop shows", s); await In(async t => { await Books.Strange(t, "report", blind ? "the shop shows lines without a time, and what comes after them cannot be read" : $"the shop does not show everything that happened at {s:O}"); return 0; }, stop); }
        // a reading with a hole does not count as the first after a restore, and the next one starts no later. A hole that the other copy found meanwhile stays, too
        const string Hole = "least(@stuck, case when stuck is distinct from @was or not @looked then stuck end)";
        await In(t => t.Do($"""
            update till.sales set stuck = {Hole}, checked = case when heard is null then null else checked end, heard = case when heard is null and {Hole} is not null then null else @Now end,
              report_to = case when heard is null and {Hole} is not null then report_to else greatest(report_to, least(@seen, @Now)) end
            """, new { seen, stuck, was, looked, t.Now }), stop);
    }

    /// <summary>TILL-9: the sales are a permission that ends by itself after 36 hours; only books that add up renew it. Two copies may check at once: a mistake always shuts, a clean look counts only when nobody else looked since and the shop was not heard for the first time meanwhile; else they are looked at again at once.</summary>
    public Task<string?> Check(CancellationToken stop) => In(async t =>
    {
        await t.Do("set local statement_timeout = '60s'"); var (was, heard) = await t.One<(DateTimeOffset? Checked, DateTimeOffset? Heard)>("select checked, heard from till.sales"); var wrong = await Books.Check(t);
        await t.Do("""
            update till.sales set checked = case when checked is not distinct from @was and (heard is null) = @deaf then @Now end, until = case when @wrong::text is null and heard is not null and why is distinct from 'staff' then @until else null end,
              why = case when why = 'staff' then why when @wrong::text is not null then 'books: ' || @wrong when heard is null and stuck is not null then 'the shop does not show everything of one moment' when heard is null then 'the shop was not heard yet' end
            where @wrong::text is not null or (checked is not distinct from @was and (heard is null) = @deaf)
            """, new { t.Now, wrong, was, deaf = heard == null, until = t.Now.AddHours(36) });
        return wrong;
    }, stop);
}

/// <summary>What every copy does again and again.</summary>
sealed class Rounds(Counter counter, Work work, Gate gate, TillSettings set, ILogger<Rounds> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stop) => Task.WhenAll(Loop("orders", set.RoundMilliseconds, Orders, stop), Loop("shares", set.RoundMilliseconds, Shares, stop), Loop("report", set.ReportSeconds * 1000, Report, stop), Loop("check", 1000, Check, stop));
    int reports;
    async Task Loop(string name, int pause, Func<CancellationToken, Task> act, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { if (gate.Open) await act(stop); }
            catch (Exception e) when (e is NpgsqlException or TimeoutException or IOException or ShopAway or Refuse) { log.LogWarning("{Name}: {Why}", name, e.Message); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogError(e, "{Name}", name); }              // our mistake: loud, but the other rounds go on
            try { await Task.Delay(gate.Open ? pause : 200, stop); } catch (OperationCanceledException) { return; }
        }
    }
    async Task Orders(CancellationToken stop)
    {
        for (; ; )
        {
            var due = await counter.Due(stop);
            await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = Counter.AtOnce, CancellationToken = stop }, async (id, _) =>
            {
                try { await counter.Settle(id); } catch (Exception e) when (e is ShopAway or NpgsqlException or TimeoutException) { log.LogInformation("order {Id}: {Why}", id, e.Message); }
            });
            if (due.Count < Counter.AtOnce) return;
        }
    }
    /// <summary>SHARE-3: each in an act of its own, so that one that cannot be done holds up no other.</summary>
    async Task Shares(CancellationToken stop)
    {
        foreach (var id in await work.In(async t => { await gate.Same(t); return await Books.TimesUp(t); }, stop: stop))
            try { await work.In(async t => { await gate.Same(t); await Books.TimeUp(t, id); return 0; }, stop: stop); }
            catch (Exception e) when (e is PostgresException { SqlState: ['2', '2' or '3', ..] } or InvalidOperationException) { log.LogError(e, "SHARE: this one cannot be closed: {Id}", id); }
    }
    Task Report(CancellationToken stop) => counter.Report(reports++ % 60 == 0 ? Counter.Long : TimeSpan.FromHours(1), stop);
    async Task Check(CancellationToken stop)
    {
        if (!await work.In(t => t.One<bool>("select checked is null or checked < @before from till.sales", new { before = t.Now.AddSeconds(-set.CheckSeconds) }), stop: stop)) return;
        if (await counter.Check(stop) is { } wrong) log.LogError("SALES SHUT, the books do not add up: {Wrong}", wrong);
    }
}
