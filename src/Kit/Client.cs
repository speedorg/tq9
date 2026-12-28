using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Online.Contract;
using Online.Door;

namespace Online.Kit;

/// <summary>What came back: the answer, or a "no" with its name.</summary>
public sealed record Said<T>(int Status, T? Value, No? No, string Trace)
{
    public T Ok => No == null && Value != null ? Value : throw new InvalidOperationException($"{typeof(T).Name}: {Status} {No?.Refusal} (trace {Trace})");
    public string? Refusal => No?.Refusal;
}

/// <summary>SHELL-12: a "no" that is not in the list. Nothing catches it.</summary>
public sealed class NakedNo(string what) : Exception(what);

public sealed class Person(string login)
{
    public string Login { get; } = login;
    public string Access { get; set; } = "";
    public string Refresh { get; set; } = "";
    public string Account { get; set; } = "";
    /// <summary>One key per community (PASS-5), as PKCS8 so that it can be kept.</summary>
    public Dictionary<string, string> Keys { get; init; } = [];
    public ECDsa Key(string community)
    {
        lock (Keys)
        {
            var e = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            if (Keys.TryGetValue(community, out var had)) e.ImportPkcs8PrivateKey(Convert.FromBase64String(had), out _);
            else Keys[community] = Convert.ToBase64String(e.ExportPkcs8PrivateKey());
            return e;
        }
    }
    public string PublicKey(string community) { using var k = Key(community); return Paper.Text(k.ExportSubjectPublicKeyInfo()); }
    /// <param name="cityKey">The open key of whoever he is talking to.</param>
    public string Prove(string community, string challenge, string cityKey) { using var k = Key(community); return Paper.Text(k.SignData(Paper.Proof(community, challenge, cityKey), HashAlgorithmName.SHA256)); }
}

/// <summary>One PC with a second place on the sofa: it makes a key for it and keeps it.</summary>
public sealed class Sofa(Client c, Person at)
{
    readonly Person keys = new("sofa");
    public string Mark { get; init; } = Guid.NewGuid().ToString("N");
    public string Number = "", Code = "";
    public async Task<Said<SeatCodeAnswer>> Show(City city, string? life = null) { var a = await c.As<SeatCodeAnswer>(at, "/v1/seat/code", new SeatCodeAsk(city.Id, keys.PublicKey(city.Id), Mark, life ?? city.Life)); if (a.Value is { } v) (Code, Number) = (v.Code, v.Number); return a; }
    public Task<Said<SeatPassAnswer>> Fetch(string? number = null) => c.As<SeatPassAnswer>(at, "/v1/seat/pass", new SeatPassAsk(number ?? Number));
    /// <summary>null = he is in.</summary>
    public string? Sit(City city, string pass, bool stands = false, Sofa? as_ = null) { var q = city.Gate.Challenge(); return city.Gate.Sit(pass, q, keys.Prove(city.Id, q, city.Open), (as_ ?? this).Mark, city.Life, stands, out _); }
}

/// <summary>Speaks to one backend, to both copies in turn. This is what the game and its servers will do.</summary>
public sealed class Client(Stack s, HttpClient? own = null)
{
    static readonly HttpClient Shared = new(new SocketsHttpHandler { MaxConnectionsPerServer = 400, PooledConnectionLifetime = TimeSpan.FromMinutes(2), ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(30) };
    readonly HttpClient http = own ?? Shared;
    int turn;
    /// <summary>Only this copy; null = in turn.</summary>
    public string? Only { get; init; }
    public Stack Stack => s;
    /// <summary>As a sensible game does: asks again when we say "try-again". 0 = shows every one, for measuring and for the tests about it.</summary>
    public int Patience { get; init; }
    public CancellationToken Stop { get; init; }
    static int waits; public static int Waits => waits;
    string Copy() => Only ?? Stack.Copies[(Interlocked.Increment(ref turn) & int.MaxValue) % 2];

    public async Task<Said<T>> Send<T>(HttpMethod how, string path, Func<HttpContent>? body = null, string? auth = null, string? copy = null)
    {
        for (var i = 0; ; i++)
        {
            var a = await Once<T>(how, path, body?.Invoke(), auth, copy); if (a.Refusal != Refusals.TryAgain || i >= Patience) return a;
            Interlocked.Increment(ref waits); await Task.Delay(300 * (i + 1), Stop);
        }
    }
    async Task<Said<T>> Once<T>(HttpMethod how, string path, HttpContent? body, string? auth, string? copy)
    {
        copy ??= Copy(); var staff = path.StartsWith("/staff/");
        using var q = new HttpRequestMessage(how, (staff ? s.StaffAddress(copy) : s.Address(copy)) + path) { Content = body };
        if ((auth ?? (staff ? "Staff " + s.StaffKey : null)) is { } a) q.Headers.TryAddWithoutValidation("Authorization", a);
        using var r = await http.SendAsync(q, Stop); var text = await r.Content.ReadAsStringAsync(Stop);
        var trace = r.Headers.TryGetValues(Heads.Trace, out var t) ? t.First() : "";
        if (!r.IsSuccessStatusCode)
            return new((int)r.StatusCode, default, Parse<No>(text) is { Refusal: { } n } no && Refusals.All.Contains(n) ? no : throw new NakedNo($"{path}: {(int)r.StatusCode} without one of our names: {text} (trace {trace})"), trace);
        return new((int)r.StatusCode, typeof(T) == typeof(string) ? (T)(object)text : Parse<T>(text), null, trace);
    }
    static T? Parse<T>(string text)
    {
        try { return Json.Default.GetTypeInfo(typeof(T)) == null ? JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web) : (T?)JsonSerializer.Deserialize(text, typeof(T), Json.Default); } catch (JsonException) { return default; }
    }
    public Task<Said<T>> Post<T>(string path, object? body = null, string? auth = null, string? copy = null) =>
        Send<T>(HttpMethod.Post, path, () => new StringContent(body as string ?? (body == null ? "{}" : JsonSerializer.Serialize(body, body.GetType(), Json.Default)), Encoding.UTF8, "application/json"), auth, copy);
    public Task<Said<T>> Get<T>(string path, string? auth = null, string? copy = null) => Send<T>(HttpMethod.Get, path, null, auth, copy);

    // ---- login
    public async Task<Said<TokenAnswer>> Token(Dictionary<string, string> form, string? copy = null) => await Send<TokenAnswer>(HttpMethod.Post, "/v1/token", () => new FormUrlEncodedContent(form), null, copy);
    byte[]? store;
    /// <summary>Our own stand-in for Store: seals what the store's ticket says.</summary>
    public string Ticket(string storeNumber, string challenge, uint app = 1000, DateTimeOffset? at = null, bool owns = true, bool borrowed = false)
    {
        store ??= Convert.FromHexString(File.ReadAllText(Path.Combine(s.Keys, "store.key")));
        var plain = JsonSerializer.SerializeToUtf8Bytes(new Ticket(storeNumber, app, at ?? s.Now, owns, borrowed, challenge)); var b = new byte[plain.Length + 28];
        RandomNumberGenerator.Fill(b.AsSpan(0, 12));
        using var a = new AesGcm(store, 16); a.Encrypt(b.AsSpan(0, 12), plain, b.AsSpan(28), b.AsSpan(12, 16));
        return Paper.Text(b);
    }
    public Task<Said<TokenAnswer>> WithTicket(string ticket, string? copy = null) => Token(new() { ["grant_type"] = Grants.Ticket, ["ticket"] = ticket }, copy);
    public Task<Said<TokenAnswer>> Again(string refresh, string? copy = null) => Token(new() { ["grant_type"] = Grants.Refresh, ["refresh_token"] = refresh }, copy);
    /// <summary>As the game does it: ask for a number, get a ticket from Store (here: the stand-in), show it.</summary>
    public async Task<Said<TokenAnswer>> TryEnter(Person p)
    {
        var c = await Post<ChallengeAnswer>("/v1/challenge"); if (c.No != null) return new(c.Status, null, c.No, c.Trace);
        return Keep(p, await WithTicket(Ticket(p.Login, c.Ok.Challenge)));
    }
    public async Task<Person> Enter(string login)
    {
        var p = new Person(login); _ = (await TryEnter(p)).Ok; p.Account = (await Post<MeAnswer>("/v1/me", null, Bearer(p))).Ok.Account; return p;
    }
    public static Said<TokenAnswer> Keep(Person p, Said<TokenAnswer> a) { if (a.Value is { } v) (p.Access, p.Refresh) = (v.AccessToken, v.RefreshToken); return a; }
    public static string Bearer(Person p) => "Bearer " + p.Access;
    public Task<Said<MeAnswer>> Me(Person p, string? copy = null) => Post<MeAnswer>("/v1/me", null, Bearer(p), copy);
    public Task<Said<T>> As<T>(Person p, string path, object? body = null, string? copy = null) => Post<T>(path, body, Bearer(p), copy);

    // ---- communities
    public Task<Said<RegisterAnswer>> Register(Person p, string name, Guid? request = null, string? open = null) => As<RegisterAnswer>(p, "/v1/communities/register", new RegisterAsk((request ?? Guid.NewGuid()).ToString(), name, open ?? City.NewKey().Open));
    public Task<Said<NewKeyAnswer>> NewKey(Person p, string community, Guid? request = null, string? open = null) => As<NewKeyAnswer>(p, "/v1/communities/new-key", new NewKeyAsk((request ?? Guid.NewGuid()).ToString(), community, open));
    /// <summary>The list as a player's program takes it: the keys from the roots, then the list with the key for it.</summary>
    public async Task<CityRow[]> Cities(string? copy = null) { var b = new KeyBook(s.World, s.Roots, KeysMemory.None); var a = await Get<ServersAnswer>("/v1/servers", null, copy); _ = b.Take(a.Ok.Keys); return (b.Open(a.Ok.Cities, Kinds.Cities, Json.Default.CitiesBody, null, out var why) ?? throw new InvalidOperationException("the list of cities: " + why)).Cities; }
    public async Task<City> NewCity(Person owner, string name = "Test city") { var k = City.NewKey(); var r = (await Register(owner, name, null, k.Open)).Ok; return new City(this, r.Community, r.Key!, k.Secret); }
    public Task<Said<SeatLookAnswer>> Look(Person p, string code) => As<SeatLookAnswer>(p, "/v1/seat/look", new SeatAsk(code));
    public Task<Said<Yes>> Confirm(Person p, string code) => As<Yes>(p, "/v1/seat/confirm", new SeatAsk(code));
    public Task<Said<PassAnswer>> Pass(Person p, string community) => As<PassAnswer>(p, "/v1/pass", new PassAsk(community, p.PublicKey(community)));

    // ---- staff
    public Task<Said<DeleteAnswer>> Delete(Person p, bool evenCoins = false, Guid? request = null) => As<DeleteAnswer>(p, "/v1/me/delete", new DeleteAsk((request ?? Guid.NewGuid()).ToString(), evenCoins));
    public Task<Said<Yes>> Stay(Person p, string number) => As<Yes>(p, "/v1/me/stay", new StayAsk(number));
    public Task<Said<Yes>> Ban(string account, DateTimeOffset? until = null, Guid? request = null, string reason = "cheating") =>
        Post<Yes>("/staff/ban", new BanAsk((request ?? Guid.NewGuid()).ToString(), account, reason, until, "tester", null));
    public Task<Said<Yes>> Unban(string account, Guid? request = null) => Post<Yes>("/staff/unban", new UnbanAsk((request ?? Guid.NewGuid()).ToString(), account, "tester"));
    public async Task MoveClock(TimeSpan by) { s.Ahead += by; foreach (var c in Stack.Copies) _ = (await Post<Yes>("/staff/clock?seconds=" + (long)by.TotalSeconds, null, null, c)).Ok; }
}

/// <summary>A community's server: reports, reads its news, lets people in.</summary>
public sealed class City(Client c, string id, string key, string secret, GateMemory? memory = null, TimeProvider? clock = null)
{
    public string Id => id;
    public string Key { get; set; } = key;
    /// <summary>The name it gave its own life; another one when it is put back from a copy.</summary>
    public string Life { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>The city's own key pair. The secret half stays on its machine.</summary>
    public static (string Secret, string Open) NewKey() { using var e = ECDsa.Create(ECCurve.NamedCurves.nistP256); return (Convert.ToBase64String(e.ExportPkcs8PrivateKey()), Paper.Text(e.ExportSubjectPublicKeyInfo())); }
    static string OpenOf(string secret) { using var e = ECDsa.Create(); e.ImportPkcs8PrivateKey(Convert.FromBase64String(secret), out _); return Paper.Text(e.ExportSubjectPublicKeyInfo()); }
    public string Secret => secret;
    public string Open { get; } = OpenOf(secret);
    public string Auth => $"Server {id}.{Key}";
    public CityGate Gate { get; private set; } = new(memory ?? CityGate.Fresh(c.Stack.World, id), clock ?? TimeProvider.System, OpenOf(secret), c.Stack.Roots);
    /// <summary>The program of the city ends and starts again from what it kept.</summary>
    public void Restart(TimeProvider? with = null) => Gate = new CityGate(JsonSerializer.Deserialize(JsonSerializer.Serialize(Gate.Memory(), Json.Default.GateMemory), Json.Default.GateMemory)!, with ?? clock ?? TimeProvider.System, Open, c.Stack.Roots);
    public Task<Said<AliveAnswer>> Alive(int port = 7777, int players = 1, string? relay = null) => c.Post<AliveAnswer>("/v1/alive", new AliveAsk(port, players, 64, "0.1", relay), Auth);
    public Task<Said<NewsAnswer>> News(string? after = null) => c.Get<NewsAnswer>("/v1/news?" + (after == null ? Gate.Question() : "after=" + after), Auth);
    public async Task<OrdersBody> Listen() 
    {
        for (var anew = false; ;)
        {
            var from = Gate.After; var n = (await News()).Ok; var no = Gate.Take(n); if (no != null && Gate.After == from) throw new InvalidOperationException("the city does not take the news: " + no);
            // a key was withdrawn: from the start, and only an answer that brings nothing ends it
            anew |= no != null || long.Parse(Gate.After) < long.Parse(from); var o = no == null ? c.Stack.Read(n) : null; if (o != null && (!anew || o.Next == o.After)) return o;
        }
    }
    /// <summary>The news in clear, checked as the city does.</summary>
    public async Task<OrdersBody> Read(string? after = null) => c.Stack.Read((await News(after)).Ok);
    /// <summary>null = he is in.</summary>
    public string? Join(Person p, string pass) { var q = Gate.Challenge(); return Gate.Check(pass, q, p.Prove(id, q, Open), out _); }
}
