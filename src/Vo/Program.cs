using System.Diagnostics;
using System.Text.Json;
using ConsoleAppFramework;
using Online.Contract;
using Online.Kit;

// The list of commands ("vo --help") is made by the build from the methods below; "vo requests" asks the running program for its own list.
var app = ConsoleApp.Create();
app.Add<Commands>();
ConsoleApp.LogError = m => Console.Error.WriteLine(m.Replace("System.InvalidOperationException: ", "").Split("\n   at ")[0].Trim());
await app.RunAsync(args);

/// <summary>What <c>vo</c> remembers between two calls: who is logged in, which cities, what they know.</summary>
sealed class Notes
{
    public Dictionary<string, Someone> People { get; set; } = [];
    public Dictionary<string, Town> Cities { get; set; } = [];
    public sealed record Someone(string Access, string Refresh, string Account, Dictionary<string, string> Keys, Dictionary<string, string> Passes);
    public sealed record Town(string Id, string Key, string Secret, GateMemory Memory);
}

sealed class Commands
{
    const string Name = "main";
    static string NotesFile => Path.Combine(Pg.Run, Name, "notes.json");
    static readonly JsonSerializerOptions Nice = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    static Stack Here() => Stack.Find(Name) ?? throw new InvalidOperationException("nothing here yet: vo start");
    static Notes Read() => File.Exists(NotesFile) ? JsonSerializer.Deserialize<Notes>(File.ReadAllText(NotesFile))! : new();
    static void Keep(Notes n) => File.WriteAllText(NotesFile, JsonSerializer.Serialize(n));
    static void Show<T>(Said<T> a)
    {
        if (a.No != null) Environment.ExitCode = 1;
        Console.WriteLine((a.No != null ? $"NO {a.Status} {JsonSerializer.Serialize(a.No, Json.Default.No)}" : a.Value is string s ? s : JsonSerializer.Serialize(a.Value, Nice)) + $"\n   trace {a.Trace}");
    }
    /// <summary>What a copy said at its start; anything but READY is a failure of this call.</summary>
    static void Started(params string[] all) { foreach (var said in all) { Console.WriteLine(said); if (!said.StartsWith("READY")) Environment.ExitCode = 1; } }
    static Person Who(Notes n, string name) => n.People.TryGetValue(name, out var p) ? new Person(name) { Access = p.Access, Refresh = p.Refresh, Account = p.Account, Keys = p.Keys } : throw new InvalidOperationException($"{name} is not logged in: vo login {name}");
    static City Town(Notes n, Client c, string city) => n.Cities.TryGetValue(city, out var t) ? new City(c, t.Id, t.Key, t.Secret, t.Memory) : throw new InvalidOperationException($"no city {city}: vo register <who> {city}");
    static string Account(Notes n, string who) => Guid.TryParse(who, out _) ? who : Who(n, who).Account;

    /// <summary>Starts everything: PostgreSQL, the database, two copies of the door, two of the till, the pretend shop, the keeper of the journals. The first time it also makes them.</summary>
    /// <param name="port">First of ten ports.</param>
    /// <param name="set">Settings of the program that stay from now on, for example TraceShare=0.01,Connections=40.</param>
    public async Task Start(int port = 5500, string set = "")
    {
        var s = Stack.Find(Name) ?? await Stack.Make(Name, port, till: true, keeper: true); s.KillAll();
        if (s.Old) throw new InvalidOperationException("the steps in db/ have changed since this test place was made: vo reset makes a new one");
        foreach (var x in set.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', 2))) s.More[x[0]] = x.Length == 2 ? x[1] : throw new InvalidOperationException("--set Name=value,Name=value");
        Started(await s.StartAll());
        Console.WriteLine($"copies: {s.Address("a")}  {s.Address("b")}   staff only: {s.StaffAddress("a")}   files: {s.Folder}");
        if ((await s.StateOf()) != "open") Environment.ExitCode = 1;
    }
    /// <summary>Stops both copies. The database stays.</summary>
    public void Stop() { Here().KillAll(); Console.WriteLine("stopped"); }
    /// <summary>Throws the whole test place away and makes a new one.</summary>
    public async Task Reset() { var port = 5500; if (Stack.Rest(Name) is { } s) { if (s.Ports.Length > 0) port = s.Ports[0]; await s.Remove(); } await Start(port); }
    /// <summary>Open or shut, and why; who is logged in; which cities.</summary>
    public async Task State()
    {
        var s = Here(); Console.WriteLine("gate: " + await s.StateOf());
        foreach (var c in Stack.Copies) try { Show(await new Client(s).Get<WellAnswer>("/v1/well", null, c)); } catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Console.WriteLine($"copy {c} does not run"); }
        var n = Read(); Console.WriteLine("people: " + string.Join(", ", n.People.Select(p => $"{p.Key} = {p.Value.Account}")) + "\ncities: " + string.Join(", ", n.Cities.Select(c => $"{c.Key} = {c.Value.Id}")));
    }

    /// <summary>Logs in as anybody: ticket (stand-in for Store) or test login.</summary>
    /// <param name="who">Any name; it is his Store number here.</param>
    /// <param name="test">Use the test login instead of a ticket.</param>
    public async Task Login([Argument] string who, bool test = false)
    {
        var c = new Client(Here()); var n = Read(); var p = new Person(who) { Keys = n.People.TryGetValue(who, out var had) ? had.Keys : [] };
        var a = test ? Client.Keep(p, await c.Token(new() { ["grant_type"] = Grants.Test, ["name"] = who })) : await c.TryEnter(p);
        if (a.No != null) { Show(a); Environment.ExitCode = 1; return; }
        p.Account = (await c.Me(p)).Ok.Account; n.People[who] = new(p.Access, p.Refresh, p.Account, p.Keys, had?.Passes ?? []); Keep(n);
        Console.WriteLine($"{who} is in, account {p.Account}\n   trace {a.Trace}");
    }
    /// <summary>Trades the refresh token for new ones.</summary>
    /// <param name="who">Somebody who is logged in.</param>
    public async Task Refresh([Argument] string who)
    {
        var n = Read(); var p = Who(n, who); var a = Client.Keep(p, await new Client(Here()).Again(p.Refresh)); Show(new Said<string>(a.Status, "new tokens", a.No, a.Trace));
        n.People[who] = n.People[who] with { Access = p.Access, Refresh = p.Refresh }; Keep(n);
    }
    /// <summary>All requests the running program knows, and who may send them.</summary>
    public async Task Requests() { foreach (var l in (await new Client(Here()).Get<string[]>("/staff/requests")).Ok) Console.WriteLine(l); }
    /// <summary>Sends any request: vo call /v1/me --as kim, vo call "/v1/news?after=0" --city my.</summary>
    /// <param name="path">As "vo requests" shows it.</param>
    /// <param name="body">JSON; nothing = {}.</param>
    /// <param name="as">Somebody who is logged in.</param>
    /// <param name="city">A city of ours.</param>
    /// <param name="copy">a or b; else in turn.</param>
    public async Task Call([Argument] string path, [Argument] string body = "{}", string @as = "", string city = "", string? copy = null)
    {
        var c = new Client(Here()); var n = Read(); var auth = @as != "" ? Client.Bearer(Who(n, @as)) : city != "" ? Town(n, c, city).Auth : null;
        if (!path.StartsWith("/")) path = "/" + path;                  // git bash turns /v1/me into a folder
        var get = path.Split('?')[0] is "/v1/servers" or "/v1/keys" or "/v1/well" or "/v1/news" or "/staff/requests";
        var a = get ? await c.Get<JsonElement>(path, auth, copy) : await c.Post<JsonElement>(path, body, auth, copy); Show(a); if (a.No != null) Environment.ExitCode = 1;
    }

    /// <summary>Registers a community and remembers its key.</summary>
    /// <param name="who">The owner.</param>
    /// <param name="city">Its name.</param>
    public async Task Register([Argument] string who, [Argument] string city)
    {
        var c = new Client(Here()); var n = Read(); var k = Online.Kit.City.NewKey(); var a = await c.Register(Who(n, who), city, null, k.Open); Show(a.Value == null ? a : a with { Value = a.Value with { Key = "(kept)" } });
        if (a.Value is { } v) { n.Cities[city] = new(v.Community, v.Key!, k.Secret, CityGate.Fresh(c.Stack.World, v.Community)); Keep(n); }
    }
    /// <summary>Plays a city's server: says "I live" once and reads its news.</summary>
    /// <param name="city">A city of ours.</param>
    public async Task City([Argument] string city)
    {
        var c = new Client(Here()); var n = Read(); var t = Town(n, c, city); Show(await t.Alive()); if (await Listen(c, t, n, city, show: true) is { } no) { Console.WriteLine("NO " + no); Environment.ExitCode = 1; }
    }
    /// <summary>Asks as long as an answer brings something: only then it is the whole, also after a key was withdrawn.</summary>
    static async Task<string?> Listen(Client c, City t, Notes n, string city, bool show)
    {
        while (true)
        {
            var from = t.Gate.After; var news = await t.News(); if (news.Value is not { } what) { if (show) Show(news); return null; }
            var no = t.Gate.Take(what); n.Cities[city] = n.Cities[city] with { Memory = t.Gate.Memory() }; Keep(n);
            if (no != null && t.Gate.After == from) return no;                    // else the answer itself took the key away that signed what we know: from the start then
            if (no != null) continue;
            var o = c.Stack.Read(what); if (show) Console.WriteLine(JsonSerializer.Serialize(o, Json.Default.OrdersBody));
            if (o.Next == o.After) return null;
        }
    }
    /// <summary>Gets a pass and shows it to the city; with --offline an old pass is shown and the backend is not asked.</summary>
    /// <param name="who">The player.</param>
    /// <param name="city">Where he wants to go.</param>
    public async Task Join([Argument] string who, [Argument] string city, bool offline = false)
    {
        var c = new Client(Here()); var n = Read(); var p = Who(n, who); var t = Town(n, c, city);
        if (!offline)
        {
            var a = await c.Pass(p, t.Id); if (a.No != null) { Show(a); Environment.ExitCode = 1; return; }
            n.People[who].Passes[city] = a.Ok.Pass; t.Gate.TakeKeys(a.Ok.Keys); n.Cities[city] = n.Cities[city] with { Memory = t.Gate.Memory() }; Keep(n);
            if (await Listen(c, t, n, city, show: false) is { } why) { Console.WriteLine("NO, the city does not take the news: " + why); Environment.ExitCode = 1; return; }
        }
        if (!n.People[who].Passes.TryGetValue(city, out var pass)) throw new InvalidOperationException("he has no pass for it yet");
        var no = t.Join(p, pass); n.People[who] = n.People[who] with { Keys = p.Keys }; n.Cities[city] = n.Cities[city] with { Memory = t.Gate.Memory() }; Keep(n);
        Console.WriteLine(no == null ? $"{who} is in {city}" : $"NO {no}"); if (no != null) Environment.ExitCode = 1;
    }
    /// <summary>Bans; without --days for good.</summary>
    /// <param name="who">A name from "vo login" or an account number.</param>
    /// <param name="request">To send the same ban again after a lost answer: its number.</param>
    public async Task Ban([Argument] string who, double days = 0, Guid? request = null)
    {
        var s = Here(); var r = request ?? Guid.NewGuid(); Console.WriteLine("request " + r); Show(await new Client(s).Ban(Account(Read(), who), days > 0 ? s.Now.AddDays(days) : null, r));
    }
    /// <summary>Lifts all his bans.</summary>
    /// <param name="who">A name from "vo login" or an account number.</param>
    /// <param name="request">To send the same one again after a lost answer: its number. A new number would also lift a ban made since.</param>
    public async Task Unban([Argument] string who, Guid? request = null) { var r = request ?? Guid.NewGuid(); Console.WriteLine("request " + r); Show(await new Client(Here()).Unban(Account(Read(), who), r)); }

    /// <summary>All tables, or the newest rows of one. Reads as the administrator of this test place.</summary>
    /// <param name="table">As shown without it, for example door.account.</param>
    /// <param name="find">Only rows with this text in them.</param>
    public async Task Rows([Argument] string table = "", string find = "", int most = 20)
    {
        var s = Here(); var all = await s.Tables();
        if (table == "") { foreach (var t in all) Console.WriteLine($"{await s.Ask<long>($"select count(*) from {t}"),8}  {t}"); return; }
        if (!all.Contains(table)) throw new InvalidOperationException("no such table: vo rows");
        foreach (var r in await s.Rows($"select row_to_json(x)::text as r from {table} x where row_to_json(x)::text like '%{find.Replace("'", "''")}%' order by ctid desc limit {most}")) Console.WriteLine(r["r"]);
    }
    /// <summary>One request from the call to the disk.</summary>
    /// <param name="id">The number shown under every answer, or last.</param>
    public void Trace([Argument] string id = "last") => Console.WriteLine(Traces.Tree(Here().Traces, id));
    /// <summary>Where the time of one kind of request goes, over the last minutes.</summary>
    /// <param name="path">For example /v1/token.</param>
    public void Where([Argument] string path, double minutes = 10) => Console.WriteLine(Traces.Where(Here().Traces, path, DateTime.UtcNow.AddMinutes(-minutes)));
    /// <summary>Load at a fixed rate: login known refresh servers me pass alive purse spend buy.</summary>
    /// <param name="what">Which request.</param>
    public async Task Load([Argument] string what, double rate = 100, int seconds = 10) { await Pg.Admin(); Console.WriteLine(await Online.Kit.Load.Of(new Client(Here()), what, rate, seconds, Here().Till ? new Shopping(Here()) : null)); }        // first the promise to the disk, which the tests take away
    // ---- the till
    /// <summary>What he has: coins, things, orders.</summary>
    public async Task Purse([Argument] string who) => Show(await new Client(Here()).As<PurseAnswer>(Who(Read(), who), "/v1/purse"));
    /// <summary>What there is and what it costs.</summary>
    public async Task Wares([Argument] string who) => Show(await new Client(Here()).As<WaresAnswer>(Who(Read(), who), "/v1/purse/wares"));
    /// <summary>Orders coins, says yes at the pretend shop, and finishes the order.</summary>
    /// <param name="coins">How many.</param>
    /// <param name="noYes">Leaves out the yes at the shop: the order stays open.</param>
    public async Task Buy([Argument] string who, [Argument] long coins = 500, bool noYes = false)
    {
        var s = Here(); var c = new Client(s); var p = Who(Read(), who); var wares = (await c.As<WaresAnswer>(p, "/v1/purse/wares")).Ok; var price = wares.Price ?? throw new InvalidOperationException("no price: " + wares.NoPrice);
        var a = await c.As<OrderAnswer>(p, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), coins, price.Currency, coins / price.Coins * price.Cents)); Show(a); if (a.Value == null || noYes) return;
        await new Shopping(s).Agree(a.Value.Order); Show(await c.As<OrderAnswer>(p, "/v1/purse/finish", new OrderAsk(a.Value.Order)));
    }
    /// <summary>Asks again how an order stands.</summary>
    public async Task Finish([Argument] string who, [Argument] string order) => Show(await new Client(Here()).As<OrderAnswer>(Who(Read(), who), "/v1/purse/finish", new OrderAsk(order)));
    /// <summary>Takes a thing for coins: hat, coat, pin, car.</summary>
    public async Task Spend([Argument] string who, [Argument] string thing = "hat") => Show(await new Client(Here()).As<SpendAnswer>(Who(Read(), who), "/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), thing, 1_000_000)));
    /// <summary>Gives an order back: the money goes back, what it paid for ends.</summary>
    public async Task GiveBack([Argument] string who, [Argument] string order) => await GiveBack(new Client(Here()), Who(Read(), who), order);
    async Task GiveBack(Client c, Person p, string order) => Show(await c.As<OrderAnswer>(p, "/v1/purse/give-back", new GiveBackAsk(order, (await c.As<PurseAnswer>(p, "/v1/purse")).Ok.Orders.FirstOrDefault(o => o.Order == order)?.Ends ?? [])));
    /// <summary>Staff: may the sales go on, what waits, what needs a person.</summary>
    public async Task Till() => Show(await new Shopping(Here()).Send<TillAnswer>("/staff/till"));
    /// <summary>Staff give coins.</summary>
    public async Task Gift([Argument] string who, [Argument] long coins, string reason = "test")
    {
        var s = Here(); var a = Account(Read(), who); _ = (await new Client(s).Post<Yes>("/staff/known", new StaffAsk(a, "vo"), "Staff " + s.StaffKey)).Ok; Show(await new Shopping(s).Send<OrderAnswer>("/staff/till/gift", new GiftAsk(Guid.NewGuid().ToString(), a, coins, "vo", reason)));
    }
    /// <summary>Gives the pretend shop a bad day, as JSON; {} is a good one.</summary>
    /// <param name="mood">For example {"late":0.3,"lateBy":3,"lost":0.2,"twice":0.1,"never":0,"down":false}.</param>
    public async Task Shop([Argument] string mood) { await new Shopping(Here()).Mood(JsonSerializer.Deserialize<JsonElement>(mood)); Console.WriteLine("the shop has now: " + mood); }
    /// <summary>The bank takes the money of an order back, all of it or some cents.</summary>
    public async Task Bank([Argument] string order, long cents = 1_000_000) { await new Shopping(Here()).Bank(order, cents); Console.WriteLine("taken back; the till reads it in the next report"); }

    /// <summary>Breaks something on purpose for some seconds: kill-a kill-b database journal old-copy.</summary>
    /// <param name="what">old-copy puts back a copy of now, bans somebody in between, and shows that the backend stays shut.</param>
    public async Task Fault([Argument] string what, int seconds = 5)
    {
        var s = Here(); var wait = TimeSpan.FromSeconds(seconds);
        switch (what)
        {
            case "kill-a" or "kill-b": s.Kill(what[^1..]); await Task.Delay(wait); Started(await s.Start(what[^1..])); break;
            case "database": await s.DatabaseAway(true); try { await Task.Delay(wait); } finally { await s.DatabaseAway(false); } break;
            case "journal": s.JournalAway(true); try { await Task.Delay(wait); } finally { s.JournalAway(false); } break;
            case "old-copy":
                s.KillAll(); await s.Backup("copyvo"); await s.StartAll(); var c = new Client(s); var p = await c.Enter("victim-" + Guid.NewGuid().ToString("N")[..6]); _ = (await c.Ban(p.Account)).Ok;
                s.KillAll(); await s.Restore("copyvo"); await s.StartAll(); Console.WriteLine("gate: " + await s.StateOf() + "   now: vo open"); break;
            default: throw new InvalidOperationException("faults: kill-a kill-b database journal old-copy");
        }
        Console.WriteLine("done: " + what);
    }
    /// <summary>Opens after a restore: replays the journals, ends all sessions. Whatever comes out, the place runs again afterwards.</summary>
    /// <param name="journalIsLost">You know that bans and deletions since the copy are lost.</param>
    /// <param name="tillJournalIsLost">You know that orders and coins since the copy are lost.</param>
    public async Task Open(bool journalIsLost = false, bool tillJournalIsLost = false)
    {
        var s = Here(); s.KillAll(); if (s.Keeper && !s.Far) Started(await s.Start("keeper"));
        foreach (var till in s.Till ? new[] { false, true } : [false]) { var (code, said) = await s.Open(till ? tillJournalIsLost : journalIsLost, till); Console.WriteLine((till ? "till: " : "door: ") + said); if (code != 0) Environment.ExitCode = code; }
        s.KillAll(); Started(await s.StartAll());          // the keeper too: it starts first and together with the others
    }
    /// <summary>Makes a further signing key and a new list of keys, signed by the first root; it is used from the next round on, without a restart.</summary>
    /// <param name="kind">pass, orders, cities, deletion, seatpass, statement, ended for whoever takes over from us, or bulk for orders to all cities.</param>
    /// <param name="kid">Its name, for example k2.</param>
    public void NewKey([Argument] string kind, [Argument] string kid) { Here().NewKey(kind, kid); Console.WriteLine("made " + kid); }
    /// <summary>Withdraws a signing key for ever.</summary>
    public void WithdrawKey([Argument] string kid) { Here().WithdrawKey(kid); Console.WriteLine("withdrawn: " + kid); }
    /// <summary>Calls a file or a program back in all cities, signed with the second key.</summary>
    /// <param name="kid">The second key, made with new-key bulk.</param>
    /// <param name="kind">file-called-back or build-dangerous.</param>
    /// <param name="hours">It counts only after so many hours.</param>
    [Command("call-back")] public async Task CallBack([Argument] string kid, [Argument] string kind, [Argument] string what, double hours = 1)
    {
        var s = Here(); var now = s.Now.ToUnixTimeSeconds(); Show(await new Client(s).Post<Yes>("/staff/bulk", new BulkAsk(Guid.NewGuid().ToString(), s.SignBulk(kid, new(s.World, now, now, kind, what, now + (long)(hours * 3600))), "vo")));
    }
    /// <summary>We are no more: no permission for a trip is given any longer, then both roots sign the word and it is told to everybody. For good.</summary>
    /// <param name="world">The name of the world, written out.</param>
    public async Task End([Argument] string world) { var s = Here(); var last = (await new Client(s).Post<EndAnswer>("/staff/end", new EndAsk(world, "vo"))).Ok.Last; s.PutEnded(s.SignEnded(1, last), s.SignEnded(2, last)); Console.WriteLine($"ended; the last permission was given before {last:u}"); }
    /// <summary>The list of cities, checked as a player's program does it.</summary>
    public async Task Cities() { foreach (var r in await new Client(Here()).Cities()) Console.WriteLine($"{r.Name,-20} {r.Players,4}/{r.Places,-4} {string.Join(" ", r.Addresses)}  {r.Community}  key {r.Key[^12..]}"); }
    /// <summary>Moves the clock of everybody forward.</summary>
    public async Task Clock([Argument] double hours) { var s = Here(); var by = TimeSpan.FromHours(hours); if (s.Till) { await new Shopping(s).MoveClock(by); s.Ahead -= by; } await new Client(s).MoveClock(by); Console.WriteLine($"{hours} hours later"); }
    /// <summary>Runs all tests, or those whose name contains the text.</summary>
    public async Task Test([Argument] string only = "", int threads = 2)
    {
        var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!.EndsWith("dotnet.exe") ? Environment.ProcessPath : "dotnet", ["exec", Path.Combine(Pg.Root, "tests/bin/Release/net10.0/Online.Tests.dll"), "-maxthreads", threads.ToString(), .. only == "" ? Array.Empty<string>() : ["-method", $"*{only}*"]]) { UseShellExecute = false })!;
        await p.WaitForExitAsync(); Environment.ExitCode = p.ExitCode;
    }
}
