using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// A shop that takes no money and has bad days on purpose. For tests only; it knows nothing of our books and shares no code with them.
// PretendShop <port> <file it remembers in> <key>
var (port, file, key) = (int.Parse(args[0]), args[1], args[2]);
var form = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var all = new ConcurrentDictionary<string, Sale>(); var buyers = new ConcurrentDictionary<string, Who>(); var gate = new Lock(); var mood = new Mood();
if (File.Exists(file)) foreach (var l in File.ReadAllLines(file)) try { var x = JsonSerializer.Deserialize<Sale>(l, form)!; all[x.Order] = x; } catch (JsonException) { }
var notes = new StreamWriter(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };

var b = WebApplication.CreateSlimBuilder(); b.Logging.ClearProviders();
var app = b.Build(); app.Urls.Add("http://127.0.0.1:" + port);
app.Use(async (h, next) => { if (h.Request.Headers.Authorization != "Shop " + key) h.Response.StatusCode = 401; else await next(h); });

// ---- what a shop offers to us
app.MapPost("/shop/begin", (HttpContext h, BeginAsk a) => Day(h, "begin", () => Change(a.Order, s => s ?? new Sale(a.Order, a.Buyer, a.Pack ?? "", "begun", a.Cents, 0, 0, false, default, Currency: a.Currency ?? "EUR", Tax: TaxOf(Of(a.Buyer).Country, a.Cents), Country: Of(a.Buyer).Country))));
app.MapGet("/shop/buyer", (HttpContext h, string buyer) => Day(h, "buyer", () => Of(buyer)));
app.MapPost("/shop/charge", (HttpContext h, OrderAsk a) => Day(h, "charge", () => Change(a.Order, s => s is { State: "begun", Agreed: true } ? s with { State = "charged" } : s)));
app.MapPost("/shop/pay-back", (HttpContext h, OrderAsk a) => Day(h, "pay-back", () =>
{
    if (mood.Denies) return false;
    return Change(a.Order, s => s is { State: "charged" or "part" } ? s with { State = "back", BackCents = s.Cents, Paybacks = s.Paybacks + 1, Why = "asked" } : s is { State: "back", ByBank: true } ? s with { Paybacks = s.Paybacks + 1 } : s) && all[a.Order].State == "back";
}));
app.MapGet("/shop/order", (HttpContext h, string order) => Day(h, "order", () => all.GetValueOrDefault(order) ?? new Sale(order, "", "", "none", 0, 0, 0, false, DateTimeOffset.UtcNow)));
app.MapGet("/shop/report", (HttpContext h, string since, int most) => mood.Largest > 0 && most > mood.Largest ? Task.FromResult(Results.StatusCode(mood.LargestIs)) : Day(h, "report", () =>
{
    var from = DateTimeOffset.Parse(since, CultureInfo.InvariantCulture); var hidden = DateTimeOffset.UtcNow.AddMilliseconds(-mood.ReportLate);
    var rows = mood.Wide > 0 && from < mood.Tie ? Math.Min(most, mood.Wide) : mood.Rows > 0 ? Math.Min(most, mood.Rows) : most; DateTimeOffset At(Sale s) => mood.Tie is { } tie && s.At > tie ? tie : s.At;
    lock (gate) return all.Values.Where(s => s.State != "begun" && At(s) >= from && (mood.ReportLate == 0 || s.At <= hidden)).OrderBy(s => s.At).SelectMany(s => mood.Again ? new[] { s, s } : [s]).Take(rows).Select(s => s with { At = At(s) }).Select(s => s.Pack switch { "torn" => (object?)new { s.Order, s.State, s.At }, "nothing" => null, "untaxed" => new { s.Order, s.State, s.Cents, s.BackCents, s.At, s.Why, s.Currency, Tax = "79", Charged = "" }, "coded" => new { s.Order, s.State, s.Cents, s.BackCents, s.At, Why = new { Code = 4 } }, _ => s }).ToArray();
}));

// ---- what buyers, banks and tests do
app.MapPost("/pretend/agree", (OrderAsk a) => Change(a.Order, s => s == null ? s : s with { Agreed = true }));
app.MapPost("/pretend/refuse", (OrderAsk a) => Change(a.Order, s => s is { State: "begun" } ? s with { State = "failed" } : s));
app.MapPost("/pretend/bank", (BankAsk a) => Change(a.Order, s => s is { State: "charged" or "part" } ? s with { BackCents = Math.Min(s.Cents, a.Cents), ByBank = a.Cents >= s.Cents, State = a.Cents >= s.Cents ? "back" : "part", Why = a.Why, Paybacks = s.Paybacks + (a.Cents >= s.Cents ? 1 : 0) } : s));
app.MapPost("/pretend/buyer", (Who a) => { buyers[a.Buyer] = a; return true; });
app.MapPost("/pretend/lie", (Sale a) => Change(a.Order, _ => a));
app.MapPost("/pretend/mood", (Mood m) => { mood = m; return true; });
app.MapPost("/pretend/pay-back-arrived", async (CancellationToken stop) => { await mood.Arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), stop); return true; });
app.MapPost("/pretend/release-pay-back", () => mood.Release.TrySetResult() ? Results.Ok() : Results.Conflict());
app.MapGet("/pretend/all", () => all.Values.OrderBy(s => s.At).ToArray());
await app.StartAsync(); Console.WriteLine($"READY {port} open"); await app.WaitForShutdownAsync();

bool Change(string order, Func<Sale?, Sale?> how)
{
    lock (gate)
    {
        var was = all.GetValueOrDefault(order); var now = how(was); if (now == null) return false; if (now == was) return true;
        // never two changes at one moment, so that a report can be read on from a time
        var soon = DateTimeOffset.UtcNow.AddMinutes(1);
        if (now.At < soon) now = now with { At = new(Math.Max(DateTimeOffset.UtcNow.UtcTicks / 10 * 10, all.Values.Select(s => s.At).Where(a => a < soon).DefaultIfEmpty().Max().UtcTicks + 10), TimeSpan.Zero) };      // a lie about next year stays one
        if (now is { Charged: null, State: "charged" or "part" or "back" }) now = now with { Charged = now.At };
        all[order] = now; notes.WriteLine(JsonSerializer.Serialize(now, form)); return true;
    }
}
Who Of(string buyer) => buyers.GetValueOrDefault(buyer) ?? new Who(buyer);
// the tax lies in the price
static long TaxOf(string country, long cents) { var share = country switch { "DE" => 19, "JP" => 10, _ => 0 }; return cents * share / (100 + share); }
// one call on a bad day: never heard, heard late, done twice, done but the answer is lost
async Task<IResult> Day<T>(HttpContext h, string what, Func<T> act)
{
    var m = mood; if (m.Only != "" && !m.Only.Split(',').Contains(what)) m = new Mood();
    if (what == "pay-back" && m.PausePayBack)
    {
        if (!m.Arrived.TrySetResult()) return Results.StatusCode(503);
        try { await m.Release.Task.WaitAsync(TimeSpan.FromSeconds(15), h.RequestAborted); }
        finally { m.Release.TrySetCanceled(); }      // a release that comes too late fails the test
    }
    bool Now(double share) => share > 0 && Random.Shared.NextDouble() < share;
    if (Now(m.Never)) { try { await Task.Delay(30_000, h.RequestAborted); } catch (OperationCanceledException) { } h.Abort(); return Results.Empty; }
    if (Now(m.Late)) await Task.Delay(m.LateBy);                   // also when nobody waits any more: it is still done
    var r = act(); if (Now(m.Twice)) r = act();
    if (Now(m.Lost)) { h.Abort(); return Results.Empty; }
    if (Now(m.Down)) return Results.StatusCode(503);
    return Results.Json<object>(r is bool done ? new { done } : r!, form);
}

/// <param name="ByBank">The bank took it back. Whoever asks for it once more then gets it twice.</param>
/// <param name="Paybacks">How often all the money really went back: more than once would be our worst mistake.</param>
sealed record Sale(string Order, string Buyer, string Pack, string State, long Cents, long BackCents, int Paybacks, bool Agreed, DateTimeOffset At, bool ByBank = false, string? Why = null, string? Currency = "EUR", long? Tax = 0, DateTimeOffset? Charged = null, string? Country = "DE");
/// <summary>Somebody who buys, as the shop knows him.</summary>
sealed record Who(string Buyer, string Country = "DE", string Currency = "EUR", bool Locked = false);
sealed record BeginAsk(string Order, string Buyer, string? Pack, long Cents, string? Currency = null);
sealed record OrderAsk(string Order);
sealed record BankAsk(string Order, long Cents, string? Why = "bank");
/// <param name="Rows">Never more lines in one answer of the report, whatever was asked for; 0 = as many as asked.</param>
/// <param name="Wide">So many lines instead, as long as it is asked from before the moment "Tie".</param>
/// <param name="Tie">Everything after this moment is reported as if it had happened at it.</param>
/// <param name="Largest">Whoever asks for more lines than this gets this answer; 0 = never.</param>
/// <param name="Again">Every line of the report comes twice.</param>
/// <summary>Shares between 0 and 1 of the calls that go wrong in this way. Only = buyer,begin,charge,pay-back,order,report; empty = all.</summary>
sealed record Mood(double Never = 0, double Late = 0, int LateBy = 1500, double Lost = 0, double Twice = 0, double Down = 0, bool Denies = false, int ReportLate = 0, string Only = "", bool PausePayBack = false, int Rows = 0, DateTimeOffset? Tie = null, bool Again = false, int Wide = 0, int Largest = 0, int LargestIs = 400)
{
    internal readonly TaskCompletionSource Arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
