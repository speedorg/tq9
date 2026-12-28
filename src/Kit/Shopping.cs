using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Online.Contract;

namespace Online.Kit;

/// <summary>Speaks to the till as the door does, and to the pretend shop as buyers and banks do.</summary>
public sealed class Shopping(Stack s)
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 200, PooledConnectionLifetime = TimeSpan.FromMinutes(2), ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(30) };
    int turn;
    public Stack Stack => s;
    /// <summary>0 = shows every "try-again"; else asks again, as a sensible door does.</summary>
    public int Patience { get; init; } = 12;

    /// <param name="who">For whom the door asks; null = a question of the staff.</param>
    public async Task<Said<T>> Send<T>(string path, object? body = null, Guid? who = null, string? copy = null, string? auth = null)
    {
        for (var i = 0; ; i++)
        {
            Said<T>? a = null;
            try { a = await Once<T>(path, body, who, copy ?? Stack.Tills[(Interlocked.Increment(ref turn) & int.MaxValue) % 2], auth); } catch (Exception e) when (i < Patience && (e is HttpRequestException or TaskCanceledException)) { }
            if (a != null && (a.Refusal is not (Refusals.TryAgain or Refusals.Shut or Refusals.JournalAway) || i >= Patience)) return a;
            await Task.Delay(200 * (i + 1));
        }
    }
    async Task<Said<T>> Once<T>(string path, object? body, Guid? who, string copy, string? auth)
    {
        var staff = path.StartsWith("/staff/");
        using var q = new HttpRequestMessage(HttpMethod.Post, (staff ? s.StaffAddress(copy) : s.Address(copy)) + path) { Content = new StringContent(body == null ? "{}" : JsonSerializer.Serialize(body, body.GetType(), Json.Default), Encoding.UTF8, "application/json") };
        q.Headers.TryAddWithoutValidation("Authorization", auth ?? (staff ? "Staff " + s.TillKey("staff") : "Door " + s.TillKey("door")));
        if (who is { } w) { q.Headers.Add(Heads.Account, w.ToString()); q.Headers.Add(Heads.Buyer, Uri.EscapeDataString(Name(w))); }
        using var r = await Http.SendAsync(q); var text = await r.Content.ReadAsStringAsync(); var trace = r.Headers.TryGetValues(Heads.Trace, out var t) ? t.First() : "";
        if (r.IsSuccessStatusCode) return new((int)r.StatusCode, (T?)JsonSerializer.Deserialize(text, typeof(T), Json.Default), null, trace);
        No? no = null; try { no = JsonSerializer.Deserialize(text, Json.Default.No); } catch (JsonException) { }
        return new((int)r.StatusCode, default, no is { Refusal: { } n } && Refusals.All.Contains(n) ? no : throw new NakedNo($"{path}: {(int)r.StatusCode} without one of our names: {text} (trace {trace})"), trace);
    }

    static string Name(Guid who) => "buyer%41-" + who.ToString("N")[..8];
    public Task<Said<OrderAnswer>> Buy(Guid who, long coins = 500, long cents = 500, Guid? request = null, string currency = "EUR") => Send<OrderAnswer>("/v1/purse/buy", new BuyAsk((request ?? Guid.NewGuid()).ToString(), coins, currency, cents), who);
    public Task<Said<OrderAnswer>> Finish(Guid who, string order) => Send<OrderAnswer>("/v1/purse/finish", new OrderAsk(order), who);
    public Task<Said<SpendAnswer>> Spend(Guid who, string thing = "hat", long most = 1_000_000, Guid? request = null) => Send<SpendAnswer>("/v1/purse/spend", new SpendAsk((request ?? Guid.NewGuid()).ToString(), thing, most), who);
    /// <summary>He looks into his purse and says yes to what it names, once more if it has changed by then.</summary>
    public async Task<Said<OrderAnswer>> GiveBack(Guid who, string order)
    {
        for (var i = 0; ; i++) { var a = await GiveBack(who, order, (await Purse(who)).Orders.FirstOrDefault(o => o.Order == order)?.Ends ?? []); if (a.Refusal != Refusals.LookAgain || i == 5) return a; }
    }
    public Task<Said<OrderAnswer>> GiveBack(Guid who, string order, string[]? ends) => Send<OrderAnswer>("/v1/purse/give-back", new GiveBackAsk(order, ends), who);
    public Task<Said<Yes>> Seen(Guid who, params string[] nos) => Send<Yes>("/v1/purse/seen", new SeenAsk(nos), who);
    public Task<Said<OrderAnswer>> Found(Guid who, string reason, long coins = 10) => Send<OrderAnswer>("/v1/found", new FoundAsk(reason, coins), who);
    /// <summary>A gift of the staff, after the door has said that it keeps his number.</summary>
    public Task<Said<OrderAnswer>> Gift(Guid who, long coins, string? reason = null) => Gift(new GiftAsk(Guid.NewGuid().ToString(), who.ToString(), coins, "tester", reason ?? "sorry"));
    public async Task<Said<OrderAnswer>> Gift(GiftAsk a) { _ = (await Send<Yes>("/v1/known", null, Guid.Parse(a.Account))).Ok; return await Send<OrderAnswer>("/staff/till/gift", a); }
    // SHARE: several people pay one thing together
    public static readonly Guid Place = Guid.NewGuid();
    public Task<Said<ShareRow>> Open(Guid who, Guid[] others, string thing = "hat", long most = 1_000_000, Guid? request = null) => Send<ShareRow>("/v1/purse/share/open", new TillShareAsk((request ?? Guid.NewGuid()).ToString(), Place.ToString(), thing, most, [.. others.Select(o => o.ToString())]), who);
    public Task<Said<ShareRow>> Join(Guid who, string id, long most = 1_000_000, Guid? request = null) => Send<ShareRow>("/v1/purse/share/join", new ShareJoinAsk((request ?? Guid.NewGuid()).ToString(), id, most), who);
    public Task<Said<ShareRow>> Leave(Guid who, string share) => Send<ShareRow>("/v1/purse/share/leave", new ShareLeaveAsk(share), who);
    public Task<Said<ShareRow>> Close(Guid who, string id) => Send<ShareRow>("/v1/purse/share/close", new ShareCloseAsk(id), who);
    public async Task<PurseAnswer> Purse(Guid who) => (await Send<PurseAnswer>("/v1/purse", null, who)).Ok;
    public async Task<TillAnswer> State() => (await Send<TillAnswer>("/staff/till")).Ok;
    /// <summary>A whole order on a good day.</summary>
    public async Task<string> Bought(Guid who, long coins = 500, long cents = 500, string currency = "EUR")
    {
        var o = (await Buy(who, coins, cents, currency: currency)).Ok.Order; await Agree(o); var a = (await Finish(who, o)).Ok; return a.State == "paid" ? o : throw new InvalidOperationException("the order is " + a.State);
    }
    public async Task MoveClock(TimeSpan by) { s.Ahead += by; foreach (var c in Stack.Tills) _ = (await Once<Yes>("/staff/clock?seconds=" + (long)by.TotalSeconds, null, null, c, null)).Ok; }

    // ---- the pretend shop
    public sealed record Sale(string Order, string Buyer, string Mark, string State, long Cents, long BackCents, int Paybacks, bool Agreed, DateTimeOffset At, string? Why = null, string Currency = "EUR", string Country = "DE", long Tax = 0, DateTimeOffset? Charged = null);
    async Task Pretend(string what, object body) { using var q = Ask(HttpMethod.Post, "/pretend/" + what); q.Content = new StringContent(JsonSerializer.Serialize(body, JsonSerializerOptions.Web), new MediaTypeHeaderValue("application/json")); using var r = await Http.SendAsync(q); r.EnsureSuccessStatusCode(); }
    HttpRequestMessage Ask(HttpMethod how, string path) { var q = new HttpRequestMessage(how, s.Address("shop") + path); q.Headers.TryAddWithoutValidation("Authorization", "Shop " + s.TillKey("shop")); return q; }
    public Task Agree(string order) => Pretend("agree", new { order });
    /// <summary>Who he is at the shop from now on. Without this everybody is in Germany and pays in euros.</summary>
    public Task Buyer(Guid who, string country = "DE", string currency = "EUR", bool locked = false) => Pretend("buyer", new { buyer = Name(who), country, currency, locked });
    public Task Refuse(string order) => Pretend("refuse", new { order });
    /// <summary>The bank or the shop takes money back by itself.</summary>
    public Task Bank(string order, long cents = long.MaxValue, string? why = "bank") => Pretend("bank", new { order, cents, why });
    /// <summary>The shop says something that is not so.</summary>
    public Task Lie(Sale s) => Pretend("lie", s);
    /// <summary>never, late, lateBy, lost, twice, down, denies, reportLate, only, rows, tie, again: see the pretend shop. {} = a good day.</summary>
    public Task Mood(object m) => Pretend("mood", m);
    public async Task<Sale[]> Sales() { using var q = Ask(HttpMethod.Get, "/pretend/all"); using var r = await Http.SendAsync(q); return JsonSerializer.Deserialize<Sale[]>(await r.Content.ReadAsStringAsync(), JsonSerializerOptions.Web)!; }
}
