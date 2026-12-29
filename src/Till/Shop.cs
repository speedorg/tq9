using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Online.Till;

/// <summary>What is true at the shop about one order.</summary>
/// <param name="State">none, begun, charged, failed, part, back</param>
/// <param name="Cents">All he paid, with the tax, in the smallest unit of the currency.</param>
/// <param name="BackCents">So much of it was paid back.</param>
/// <param name="Why">Why it went back: asked, support, bank, fraud. Null = the shop does not say.</param>
/// <param name="Tax">So much of Cents is tax. It stays the same when money goes back.</param>
/// <param name="Country">Where he paid.</param>
/// <param name="Charged">When it took the money, by its own clock.</param>
public sealed record ShopOrder(string Order, string State, long Cents, long BackCents, DateTimeOffset At, [property: JsonConverter(typeof(Word))] string? Why = null,
    [property: JsonConverter(typeof(Word))] string? Currency = null,
    [property: JsonConverter(typeof(Sum))] long? Tax = null, [property: JsonConverter(typeof(Moment))] DateTimeOffset? Charged = null, [property: JsonConverter(typeof(Word))] string? Country = null);
/// <summary>Who wants to buy, in the shop's words (TILL-16). Locked = the shop sells him nothing.</summary>
public sealed record Buyer(string Country, string Currency, bool Locked);

/// <summary>A reason that is no text, or text nobody can read, is a reason we do not know. It must not hide the money that went back.</summary>
sealed class Word : JsonConverter<string>
{
    public const string Unread = "unreadable";
    public override string Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o)
    {
        if (r.TokenType == JsonTokenType.String) try { return r.GetString()!; } catch (InvalidOperationException) { return Unread; }
        r.Skip(); return Unread;
    }
    public override void Write(Utf8JsonWriter w, string value, JsonSerializerOptions o) => w.WriteStringValue(value);
}

/// <summary>A tax that is no whole number is one that fits no order.</summary>
sealed class Sum : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o)
    {
        if (r.TokenType == JsonTokenType.Null) return null; if (r.TokenType == JsonTokenType.Number && r.TryGetInt64(out var n)) return n;
        r.Skip(); return -1;
    }
    public override void Write(Utf8JsonWriter w, long? value, JsonSerializerOptions o) => throw new NotSupportedException();
}
/// <summary>A time that is none, or one that cannot be, is not said: then the moment of the word itself counts.</summary>
sealed class Moment : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions o)
    {
        if (r.TokenType == JsonTokenType.String && r.TryGetDateTimeOffset(out var at) && at.Year is >= 2000 and <= 9000) return at;
        r.Skip(); return null;
    }
    public override void Write(Utf8JsonWriter w, DateTimeOffset? value, JsonSerializerOptions o) => throw new NotSupportedException();
}

/// <summary>The shop that takes the money. Each call may fail, come late, or have worked although no answer came. So an answer to
/// <see cref="Begin"/> or <see cref="Charge"/> counts for nothing: what is true is only what <see cref="Ask"/> and <see cref="Report"/> say (TILL-3).</summary>
public interface IShop
{
    Task<Buyer> Who(string buyer);
    Task Begin(string buyer, Books.Order o);
    Task Charge(long order);
    /// <summary>False = the shop says no, for good. Anything unclear is an exception.</summary>
    Task<bool> PayBack(long order);
    Task<ShopOrder> Ask(long order);
    /// <summary>Everything that changed at or after this time, oldest first, at most so many. It may show fewer, but of one moment at least 50 if there are so many.</summary>
    Task<ShopOrder[]> Report(DateTimeOffset since, int most);
}

/// <summary>No clear answer: try again later, on the same road.</summary>
public class ShopAway(string why, Exception? inner = null) : Exception(why, inner);
/// <summary>It heard the question and will not answer it, however often we ask.</summary>
public sealed class ShopRefuses(string why) : ShopAway(why);

/// <summary>Speaks to the pretend shop. A real one gets a class of its own beside this one.</summary>
public sealed class PretendShop(TillSettings set, byte[] key) : IShop, IDisposable
{
    readonly HttpClient http = Make(set, key);
    static HttpClient Make(TillSettings set, byte[] key)
    {
        var h = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(2), PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { BaseAddress = new Uri(set.Shop), Timeout = TimeSpan.FromSeconds(set.ShopSeconds) };
        h.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Shop " + Convert.ToHexString(key)); return h;
    }
    async Task<T> Send<T>(HttpMethod how, string path, object? body = null)
    {
        try
        {
            using var q = new HttpRequestMessage(how, path) { Content = body == null ? null : JsonContent.Create(body) };
            using var a = await http.SendAsync(q);
            if ((int)a.StatusCode is 400 or 413 or 422) throw new ShopRefuses($"{path.Split('?')[0]}: {(int)a.StatusCode}");
            if (!a.IsSuccessStatusCode) throw new ShopAway($"{path.Split('?')[0]}: {(int)a.StatusCode}");
            return await a.Content.ReadFromJsonAsync<T>(All) ?? throw new ShopAway("an empty answer");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException) { throw new ShopAway(e.Message, e); }
    }
    /// <summary>An answer with a piece missing is no answer: "done" left out must not read as "no, for good".</summary>
    static readonly JsonSerializerOptions All = new(JsonSerializerDefaults.Web) { RespectRequiredConstructorParameters = true };
    sealed record Did(bool Done);
    /// <summary>A country or a currency that is none is no answer: we never guess one.</summary>
    public async Task<Buyer> Who(string buyer)
    {
        var a = await Send<Buyer>(HttpMethod.Get, "/shop/buyer?buyer=" + Uri.EscapeDataString(buyer)); return Letters(a.Country, 2) && Letters(a.Currency, 3) ? a : throw new ShopAway("a buyer without a country or a currency");
    }
    static bool Letters(string? s, int n) => s?.Length == n && s.All(char.IsAsciiLetterUpper);
    public Task Begin(string buyer, Books.Order o) => Send<Did>(HttpMethod.Post, "/shop/begin", new { order = o.Id.ToString(), buyer, o.Pack, o.Coins, o.Currency, o.Cents });
    public Task Charge(long order) => Send<Did>(HttpMethod.Post, "/shop/charge", new { order = order.ToString() });
    public async Task<bool> PayBack(long order) => (await Send<Did>(HttpMethod.Post, "/shop/pay-back", new { order = order.ToString() })).Done;
    public async Task<ShopOrder> Ask(long order)
    {
        var a = await Send<ShopOrder>(HttpMethod.Get, "/shop/order?order=" + order); return a.Order == order.ToString() && a.State != null ? a : throw new ShopAway("an answer about another order, or without a state");
    }
    public async Task<ShopOrder[]> Report(DateTimeOffset since, int most) => [.. (await Send<JsonElement[]>(HttpMethod.Get, $"/shop/report?since={Uri.EscapeDataString(since.UtcDateTime.ToString("O"))}&most={most}")).Select(One)];
    /// <summary>Line by line: one that is not whole goes to staff and hides none after it.</summary>
    static ShopOrder One(JsonElement e)
    {
        try { if (e.Deserialize<ShopOrder>(All) is { Order: not null, State: not null } o) return o; } catch (JsonException) { }
        var at = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("at", out var x) && x.ValueKind == JsonValueKind.String && x.TryGetDateTimeOffset(out var y) ? y : default;      // so that we can read on behind it
        return new("?", e.GetRawText() is var s && s.Length > 200 ? s[..200] : s, 0, 0, at);
    }
    public void Dispose() => http.Dispose();
}

/// <summary>The real place without a real shop: nothing is on sale.</summary>
public sealed class NoShop : IShop
{
    static ShopAway No => new("there is no shop yet");
    public Task<Buyer> Who(string buyer) => throw No;
    public Task Begin(string buyer, Books.Order o) => throw No;
    public Task Charge(long order) => throw No;
    public Task<bool> PayBack(long order) => throw No;
    public Task<ShopOrder> Ask(long order) => throw No;
    public Task<ShopOrder[]> Report(DateTimeOffset since, int most) => throw No;
}
