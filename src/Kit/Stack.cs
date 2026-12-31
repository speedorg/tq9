using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Online.Contract;
using Online.Door;
using Online.Shell;
using Online.Till;

namespace Online.Kit;

/// <summary>One whole backend on this machine: its database, keys, journal, traces and two copies of the program.</summary>
public sealed class Stack
{
    /// <summary>The two copies of the door.</summary>
    public static readonly string[] Copies = ["a", "b"];
    /// <summary>The two copies of the till, and the pretend shop. They run only where somebody asked for them.</summary>
    public static readonly string[] Tills = ["till-a", "till-b"];
    static readonly string[] Everything = [.. Copies, .. Tills, "shop", "keeper"];
    static string Kind(string copy) => copy.Split('-')[0] is "till" or "shop" or "keeper" ? copy.Split('-')[0] : "door";
    /// <summary>A process number alone is not enough: after a restart of the PC it belongs to somebody else.</summary>
    sealed record Child(int Id, DateTime Born);
    sealed record Saved(int[] Ports, Dictionary<string, string> More, Dictionary<string, Child> Pids, double Ahead, bool Till, bool Keeper, string? KeeperAt = null);

    /// <summary>ONLINE_YESTERDAY: the folder with the built programs of the commit this one is based on (SHELL-19).</summary>
    public static readonly string? Yesterday = Environment.GetEnvironmentVariable("ONLINE_YESTERDAY");
    /// <summary>The copies that are started with the program of yesterday.</summary>
    public string[] Older { get; set; } = [];
    public string Name { get; }
    public string Folder => Path.Combine(Pg.Run, Name);
    public string Keys => Path.Combine(Folder, "keys");
    string Made => Path.Combine(Folder, "db-steps.txt");
    /// <summary>Made with other steps in db/ than today: such a test place cannot run any more.</summary>
    public bool Old => !System.IO.File.Exists(Made) || System.IO.File.ReadAllText(Made) != Pg.Steps;
    public string Journal => Path.Combine(Folder, "journal");
    public string Traces => Path.Combine(Folder, "traces");
    string Named => Path.Combine(Folder, "database.txt");
    /// <summary>Written down before the first database is there. A place from before that has none, and its databases are dropped by hand.</summary>
    public string Database => database ??= System.IO.File.Exists(Named) ? System.IO.File.ReadAllText(Named) : "online_" + Name.Replace('-', '_');
    string? database;
    string Own => System.IO.File.Exists(Named) ? Database : throw new InvalidOperationException(Name + " is from before the names of databases were written down: vo reset makes it anew");
    public string World { get; }
    public string TillKeysFolder => Path.Combine(Folder, "till-keys");
    public string TillJournal => Path.Combine(Folder, "till-journal");
    /// <summary>ONLINE_KEEPER=http://address and ONLINE_KEEPER_KEY: a keeper that already runs somewhere else, instead of one of our own.</summary>
    public static readonly string? Elsewhere = Environment.GetEnvironmentVariable("ONLINE_KEEPER");
    /// <summary>Its address and what our journals are called there: new for every place, for nobody can remove an old one.</summary>
    string? KeeperAt { get; init; }
    public bool Far => KeeperAt != null;
    string Kept(string what) => Far ? KeeperAt + what : Keeper ? Address("keeper") + "/" + what : Path.Combine(Folder, what);
    JournalFile FileOf(string what) => Far ? new(new KeeperPlace(Kept(what), Convert.FromHexString(System.IO.File.ReadAllText(Path.Combine(what == "journal" ? Keys : TillKeysFolder, "keeper.key"))))) : new(Path.Combine(Folder, what));
    string KeeperKeys => Path.Combine(Folder, "keeper-keys");
    void KeeperKey(string what, string folder) => System.IO.File.WriteAllText(Path.Combine(folder, "keeper.key"), Convert.ToHexString(KeeperPlace.KeyOf(Convert.FromHexString(System.IO.File.ReadAllText(Path.Combine(KeeperKeys, "keeper.key"))), Kept(what).Split('/')[^1])));
    public JournalFile TillFile => FileOf("till-journal");
    /// <summary>With a till and a pretend shop.</summary>
    public bool Till { get; private init; }
    /// <summary>The journals are kept by the keeper, as on another machine, not in a folder.</summary>
    public bool Keeper { get; private init; }
    string[] Mine => [.. Everything.Where(x => Kind(x) switch { "door" => true, "keeper" => Keeper && !Far, _ => Till })];
    /// <summary>The ports of a, b, till-a, till-b, the shop and the keeper, then the staff ports of the first four.</summary>
    public int[] Ports { get; private init; } = [];
    /// <summary>Further settings of the program (without "Online__").</summary>
    public Dictionary<string, string> More { get; private init; } = [];
    Dictionary<string, Child> pids = [];
    public JournalFile File => FileOf("journal");
    /// <summary>How far the clocks of the copies were moved; a copy that starts anew is told again.</summary>
    public TimeSpan Ahead { get => ahead; set { ahead = value; lock (pids) if (System.IO.File.Exists(Settings(Name))) Save(); } }
    TimeSpan ahead;
    public DateTimeOffset Now => DateTimeOffset.UtcNow + Ahead;

    Stack(string name) { Name = name; World = "test-" + name; }

    static string Settings(string name) => Path.Combine(Pg.Run, name, "stack.json");
    public static Stack? Find(string name)
    {
        if (!System.IO.File.Exists(Settings(name))) return null;
        var s = JsonSerializer.Deserialize<Saved>(System.IO.File.ReadAllText(Settings(name)))!;
        return new(name) { Ports = s.Ports, More = s.More, Till = s.Till, Keeper = s.Keeper, KeeperAt = s.KeeperAt, pids = s.Pids, ahead = TimeSpan.FromSeconds(s.Ahead) };
    }
    /// <summary>What is left of a place whose settings are gone or were never written; only to be removed.</summary>
    public static Stack? Rest(string name) => Find(name) ?? (Directory.Exists(Path.Combine(Pg.Run, name)) ? new(name) : null);
    void Save() => System.IO.File.WriteAllText(Settings(Name), JsonSerializer.Serialize(new Saved(Ports, More, pids, ahead.TotalSeconds, Till, Keeper, KeeperAt)));

    /// <summary>Made by hand, once: database, keys, first pass key, journal; then the gate is opened.</summary>
    public static async Task<Stack> Make(string name, int port = 0, Dictionary<string, string>? more = null, bool till = false, bool keeper = false, bool localKeeper = false, bool yesterday = false)
    {
        if (Find(name) != null) throw new InvalidOperationException(name + " is there already");
        if (new Stack(name).File.There) throw new InvalidOperationException(name + " has a journal but no settings: vo reset throws all of it away");
        var s = new Stack(name) { Ports = port == 0 ? Free(10) : [.. Enumerable.Range(port, 10)], More = more ?? [], Till = till, Keeper = keeper, KeeperAt = keeper && !localKeeper && Elsewhere != null ? $"{Elsewhere}/{name}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}-" : null };
        Directory.CreateDirectory(s.Keys); Directory.CreateDirectory(s.Traces);
        if (System.IO.File.Exists(s.Named)) await Databases.Remove(s.Database);        // what a broken first try left behind
        s.database = Databases.Fresh(name); System.IO.File.WriteAllText(s.Named + ".new", s.database); System.IO.File.Move(s.Named + ".new", s.Named, true); await Databases.Create(s.Database);
        foreach (var k in KeyFolder.Names) System.IO.File.WriteAllText(Path.Combine(s.Keys, k), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        using (var e = ECDsa.Create(ECCurve.NamedCurves.nistP256)) System.IO.File.WriteAllText(Path.Combine(s.Keys, "token.pem"), e.ExportPkcs8PrivateKeyPem());
        s.MakeRoots(); System.IO.File.Delete(s.ListFile); foreach (var (kind, kid) in new[] { (Kinds.Pass, "k1"), (Kinds.Orders, "o1"), (Kinds.Cities, "c1"), (Kinds.Deletion, "d1"), (Kinds.Seat, "s1"), (Kinds.Looks, "l1") }) s.NewKey(kind, kid);
        Directory.CreateDirectory(s.KeeperKeys); System.IO.File.WriteAllText(Path.Combine(s.KeeperKeys, "keeper.key"), (keeper && !localKeeper ? Environment.GetEnvironmentVariable("ONLINE_KEEPER_KEY") : null) ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        s.KeeperKey("journal", s.Keys); s.File.Create(); System.IO.File.WriteAllText(s.Made, Pg.Steps);
        // the whole place as it was yesterday: its form is made by yesterday's program too
        if (yesterday) { s.Older = [.. Copies, .. Tills]; await Databases.Empty(s.Database); if (await s.Migrate() is { Code: not 0 } no) throw new InvalidOperationException("the steps of yesterday: " + no.Said); }
        await s.Sql("update shell.gate set open = true, why = null");
        if (till)
        {
            Directory.CreateDirectory(s.TillKeysFolder); s.KeeperKey("till-journal", s.TillKeysFolder); s.TillFile.Create();
            foreach (var k in TillKeys.Names) System.IO.File.WriteAllText(Path.Combine(s.TillKeysFolder, k), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            System.IO.File.Copy(Path.Combine(s.TillKeysFolder, "door.key"), Path.Combine(s.Keys, "till.key"));
            await s.Sql("""
                update till.gate set open = true, why = null;
                insert into till.pack (sku, coins, cents) values ('small', 500, 499), ('middle', 1200, 999), ('big', 6500, 4999);
                insert into till.price (no, currency, coins, amount, unit) values (1, 'EUR', 1, 1, 1), (1, 'USD', 1, 1, 1), (1, 'JPY', 2, 300, 100);
                insert into till.thing (sku, coins) values ('hat', 300), ('coat', 900), ('pin', 1), ('car', 40000);
                """);
        }
        s.Save(); return s;
    }
    static readonly HashSet<int> given = [];
    /// <summary>Below the numbers that the system lends to outgoing connections: else, while a program of ours is down, one of those takes its place.</summary>
    static int[] Free(int n)
    {
        var ports = new List<int>();
        lock (given)
            while (ports.Count < n)
            {
                var p = Random.Shared.Next(20_000, 30_000); if (!given.Add(p)) continue;
                try { var l = new TcpListener(IPAddress.Loopback, p); l.Start(); l.Stop(); ports.Add(p); } catch (SocketException) { }
            }
        return [.. ports];
    }
    // ---- signing keys. The roots lie beside the folder of the keys, never in it: the program must not see them
    string RootFolder => Path.Combine(Folder, "roots");
    static string Pem(ECDsa e) => e.ExportPkcs8PrivateKeyPem();
    ECDsa Root(int n) { var e = ECDsa.Create(); e.ImportFromPem(System.IO.File.ReadAllText(Path.Combine(RootFolder, $"root{n}.pem"))); return e; }
    string[]? roots;
    public string[] Roots => roots ??= [.. new[] { 1, 2 }.Select(n => { using var e = Root(n); return Paper.Text(e.ExportSubjectPublicKeyInfo()); })];
    void MakeRoots() { Directory.CreateDirectory(RootFolder); foreach (var n in new[] { 1, 2 }) using (var e = ECDsa.Create(ECCurve.NamedCurves.nistP256)) System.IO.File.WriteAllText(Path.Combine(RootFolder, $"root{n}.pem"), Pem(e)); }
    string ListFile => Path.Combine(Keys, Signers.File);
    public string KeysNow => System.IO.File.ReadAllText(ListFile);
    /// <summary>The keys as our own list says it now.</summary>
    public KeyBook Book { get { var b = new KeyBook(World, Roots, KeysMemory.None); if (System.IO.File.Exists(ListFile)) _ = b.Take(System.IO.File.ReadAllText(ListFile)); return b; } }
    public OrdersBody Read(NewsAnswer a) { var b = Book; _ = b.Take(a.Keys); return b.Open(a.Orders, Kinds.Orders, Json.Default.OrdersBody, Audience(a.Orders), out var why) ?? throw new InvalidOperationException("news: " + why); }
    static string Audience(string text) => JsonDocument.Parse(Paper.Bytes(text.Split('.')[1])!).RootElement.GetProperty("aud").GetString()!;
    /// <summary>A list signed by a root, as a person makes it who has one.</summary>
    public string KeyList(long number, IEnumerable<KeyRow> rows, int root = 1) { using var e = Root(root); return Signed.Write(Kinds.Keys, "root" + root, e, JsonSerializer.SerializeToUtf8Bytes(new KeysBody(World, number, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), [.. rows]), Json.Default.KeysBody)); }
    /// <summary>Signs with one of our own keys, as only our program should: for tests of what a city does with it.</summary>
    public string SignWith(string file, string kind, string kid, byte[] body) { using var e = ECDsa.Create(); e.ImportFromPem(System.IO.File.ReadAllText(Path.Combine(Keys, file))); return Signed.Write(kind, kid, e, body); }
    void PutList(IEnumerable<KeyRow> rows) { var b = Book; var next = ListFile + ".new"; System.IO.File.WriteAllText(next, KeyList(b.Number + 1, rows)); System.IO.File.Move(next, ListFile, true); }
    /// <summary>One root says that we are no more, on a machine that is not ours to reach. The second one signs the very same.</summary>
    public string SignEnded(int root, DateTimeOffset last, string? successor = null)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new EndedBody(World, 1, last.ToUnixTimeSeconds(), last.ToUnixTimeSeconds()), Json.Default.EndedBody);
        if (successor != null) return SignWith($"{Kinds.Ended}-{successor}.pem", Kinds.Ended, successor, body); using var e = Root(root); return Signed.Write(Kinds.Ended, "root" + root, e, body);
    }
    /// <summary>An order to all cities, signed on the machine where the second key is.</summary>
    public string SignBulk(string kid, BulkBody body) { using var e = ECDsa.Create(); e.ImportFromPem(System.IO.File.ReadAllText(Path.Combine(RootFolder, $"{Kinds.Bulk}-{kid}.pem"))); return Signed.Write(Kinds.Bulk, kid, e, JsonSerializer.SerializeToUtf8Bytes(body, Json.Default.BulkBody)); }
    public void PutEnded(params string[] texts) { var to = Path.Combine(Keys, "ended.jws"); System.IO.File.WriteAllLines(to + ".new", texts); System.IO.File.Move(to + ".new", to, true); }
    /// <summary>KEY-4: a further key; the running copies take it at their next round, without a restart. The newest stands first.</summary>
    public void NewKey(string kind, string kid)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(kid, "^[a-z0-9]{1,20}$") || kid.StartsWith("root")) throw new ArgumentException("a key is called like k2");
        if (kind is not (Kinds.Pass or Kinds.Orders or Kinds.Cities or Kinds.Deletion or Kinds.Seat or Kinds.Ended or Kinds.Bulk or Kinds.Looks)) throw new ArgumentException("kinds: pass orders cities deletion seatpass statement ended bulk");
        if (Book.Rows.Any(k => k.Kid == kid)) throw new InvalidOperationException($"there is a key {kid} already");
        using var e = ECDsa.Create(ECCurve.NamedCurves.nistP256); System.IO.File.WriteAllText(Path.Combine(kind == Kinds.Bulk ? RootFolder : Keys, $"{kind}-{kid}.pem"), Pem(e));        // the second key is no more on our machine than a root
        PutList(Book.Rows.Prepend(new(kid, kind, Paper.Text(e.ExportSubjectPublicKeyInfo()))));
    }
    /// <summary>KEY-3: withdrawn for ever.</summary>
    public void WithdrawKey(string kid)
    {
        var rows = Book.Rows; if (rows.All(k => k.Kid != kid)) throw new InvalidOperationException($"there is no key {kid}");
        PutList(rows.Select(k => k.Kid == kid ? k with { Withdrawn = true } : k));
    }

    public async Task<string> AdminLine() => Pg.With(await Pg.Admin(), Database);
    public async Task Sql(string sql, string? copy = null) => await Pg.Sql(Pg.With(await Pg.Admin(), copy == null ? Database : Database + "_" + copy), sql);
    public async Task<T?> Ask<T>(string sql)
    {
        await using var c = new NpgsqlConnection(await AdminLine()); await c.OpenAsync(); await using var q = new NpgsqlCommand(sql, c);
        return await q.ExecuteScalarAsync() is { } r and not DBNull ? (T)r : default;
    }
    public async Task<List<Dictionary<string, object?>>> Rows(string sql)
    {
        await using var c = new NpgsqlConnection(await AdminLine()); await c.OpenAsync(); await using var q = new NpgsqlCommand(sql, c); await using var r = await q.ExecuteReaderAsync();
        var all = new List<Dictionary<string, object?>>();
        while (await r.ReadAsync()) all.Add(Enumerable.Range(0, r.FieldCount).ToDictionary(r.GetName, i => r.IsDBNull(i) ? null : r.GetValue(i)));
        return all;
    }
    /// <summary>Every table, for "look at every row".</summary>
    public async Task<string[]> Tables() => (await Rows("select schemaname || '.' || quote_ident(tablename) as t from pg_tables where schemaname not in ('pg_catalog', 'information_schema') order by 1")).Select(r => (string)r["t"]!).ToArray();

    // ---- the copies of the program
    static string Dotnet => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "../../..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
    /// <summary>A copy of the program as it was built, so that building again does not meet a running one.</summary>
    static readonly Lazy<string> Program = new(() => CopyProgram(AppContext.BaseDirectory, Path.Combine(Pg.Run, "program")));
    internal static string CopyProgram(string from, string all)
    {
        // the command line and the tests bring different files: neither removes the copies of the other
        all = Path.Combine(all, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(from))))[..12]);
        var files = Directory.GetFiles(from).Where(f => Path.GetExtension(f) is ".dll" or ".json").Order(StringComparer.Ordinal).ToArray();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(f) + "\0"));
            using var input = System.IO.File.OpenRead(f);
            hash.AppendData(SHA256.HashData(input));
        }
        var sum = Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
        var to = Path.Combine(all, sum); var dll = Path.Combine(to, "Online.Door.dll");
        if (System.IO.File.Exists(dll)) return dll;
        if (Directory.Exists(all)) foreach (var old in Directory.GetDirectories(all).Where(d => d != to && !Path.HasExtension(d))) try { System.IO.File.Delete(Path.Combine(old, "Online.Door.dll")); Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // still running
        var half = to + "." + Environment.ProcessId; Directory.CreateDirectory(half);
        foreach (var f in files) System.IO.File.Copy(f, Path.Combine(half, Path.GetFileName(f)), overwrite: true);
        if (Directory.Exists(to) && !System.IO.File.Exists(dll)) Directory.Delete(to, true);          // somebody was stopped while he removed it
        try { Directory.Move(half, to); } catch (IOException) when (System.IO.File.Exists(dll)) { Directory.Delete(half, true); }
        return dll;
    }
    public string Log(string copy) => Path.Combine(Folder, $"log-{copy}.txt");
    public string Address(string copy) => "http://127.0.0.1:" + Ports[Array.IndexOf(Everything, copy)];
    public string StaffAddress(string copy) => "http://127.0.0.1:" + Ports[6 + Array.IndexOf(Everything, copy)];
    public string StaffKey => System.IO.File.ReadAllText(Path.Combine(Keys, "staff.key"));
    /// <summary>door, staff or shop.</summary>
    public string TillKey(string which) => System.IO.File.ReadAllText(Path.Combine(TillKeysFolder, which + ".key"));

    async Task<Process> Launch(string copy, string log, string[] args, bool owner = false, string? user = null)
    {
        var i = Array.IndexOf(Everything, copy); var a = await Pg.Admin(); var kind = Kind(copy);
        var door = Older.Contains(copy) ? Path.Combine(Yesterday ?? throw new InvalidOperationException("ONLINE_YESTERDAY is not set"), "Online.Door.dll") : Program.Value;
        var dll = kind switch { "door" => door, "till" => door.Replace("Online.Door.dll", "Online.Till.dll"), "keeper" => Program.Value.Replace("Online.Door.dll", "Online.Keeper.dll"), _ => Program.Value.Replace("Online.Door.dll", "Online.PretendShop.dll") };
        if (kind == "shop") args = [Ports[i].ToString(), $"\"{Path.Combine(Folder, "shop.jsonl")}\"", TillKey("shop")];
        // through the shell, so that its lines go to a file and it lives on when we end
        if (kind == "keeper") args = [Address("keeper"), $"\"{Folder}\"", $"\"{KeeperKeys}\""];
        var line = $"\"{Dotnet}\" \"{dll}\" {string.Join(' ', args)} > \"{log}\" 2>&1";
        var p = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe", $"/d /s /c \"{line}\"") : new ProcessStartInfo("/bin/sh", ["-c", "exec " + line]);
        // on Windows only "through the shell" gives the child none of our open pipes, so whoever waits for us is not kept waiting by it
        p.UseShellExecute = OperatingSystem.IsWindows(); p.CreateNoWindow = true; p.WindowStyle = ProcessWindowStyle.Hidden; p.WorkingDirectory = Folder;
        var set = new Dictionary<string, string> { ["World"] = World, ["Copy"] = copy, ["Traces"] = Traces, ["Real"] = "false", ["Database"] = owner ? Pg.With(a, Database) : Pg.With(a, Database, user ?? kind, kind is "shop" or "keeper" ? "" : Pg.Password(user ?? kind)) };
        if (kind is "door" or "till") (set["Port"], set["StaffPort"]) = (Ports[i].ToString(), Ports[i + 6].ToString());
        if (kind == "door") (set["Keys"], set["Journal"], set["PerMinute"], set["TripsPerMinute"]) = (Keys, Kept("journal"), "1000000", "1000000");
        if (kind == "door") (set["Roots"], set["Relays"]) = (string.Join(',', Roots), "relay"); if (kind == "door") (set["DeletionDays"], set["WordSeconds"]) = ("0", "0");      // most tests want him gone at once; those about the days say so
        if (kind == "till") (set["Keys"], set["Journal"], set["Shop"], set["ReportSeconds"]) = (TillKeysFolder, Kept("till-journal"), Address("shop"), "2");
        if (kind == "door" && Till) set["Till"] = string.Join(',', Tills.Select(Address));
        foreach (var (k, v) in More) set[k] = v;
        if (!p.UseShellExecute) { foreach (var (k, v) in set) p.Environment["Online__" + k] = v; return Process.Start(p)!; }
        lock (Copies)                                              // such a child takes our own environment
        {
            foreach (var (k, v) in set) Environment.SetEnvironmentVariable("Online__" + k, v);
            try { return Process.Start(p)!; } finally { foreach (var k in set.Keys) Environment.SetEnvironmentVariable("Online__" + k, null); }
        }
    }
    static string ReadShared(string f)
    {
        if (!System.IO.File.Exists(f)) return "";
        using var s = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return s.ReadToEnd();
    }
    /// <summary>Starts one copy and returns what the program said: READY ... or REFUSED TO START ...</summary>
    public Task<string> Start(string copy) => Start(copy, default, 300);
    public async Task<string> Start(string copy, CancellationToken stop, int seconds)
    {
        // else we would read the READY of the last time; the last one may take a moment to let go of its file
        for (var i = 0; ; i++) try { System.IO.File.Delete(Log(copy)); break; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 100) { await Task.Delay(50, stop); }
        stop.ThrowIfCancellationRequested();
        using var p = await Launch(copy, Log(copy), []);
        lock (pids) { pids[copy] = new(p.Id, p.StartTime.ToUniversalTime()); Save(); }
        var until = Stopwatch.StartNew();
        while (until.Elapsed.TotalSeconds < seconds)
        {
            var over = p.HasExited; var said = ReadShared(Log(copy));
            if (said.Split('\n').FirstOrDefault(l => l.StartsWith("READY") || l.StartsWith("REFUSED")) is { } l)
            {
                if (Ahead != default && l.StartsWith("READY") && Kind(copy) is "door" or "till")
                {
                    using var h = new HttpClient(); using var q = new HttpRequestMessage(HttpMethod.Post, $"{StaffAddress(copy)}/staff/clock?seconds={(long)Ahead.TotalSeconds}"); q.Headers.TryAddWithoutValidation("Authorization", "Staff " + (Kind(copy) == "till" ? TillKey("staff") : StaffKey));
                    (await h.SendAsync(q, stop)).Dispose();
                }
                return l.Trim();
            }
            if (over) return "ENDED: " + said.Trim();
            await Task.Delay(50, stop);
        }
        return "SILENT: " + ReadShared(Log(copy));
    }
    public async Task<string[]> StartAll() => [.. Keeper && !Far ? new[] { await Start("keeper") } : [], .. await Task.WhenAll(Mine.Where(x => x != "keeper").Select(Start))];
    public async Task StartAgain() { KillAll(); foreach (var said in await StartAll()) if (!said.StartsWith("READY")) throw new InvalidOperationException(said); }
    /// <summary>As when the power goes: no goodbye.</summary>
    public void Kill(string copy)
    {
        Child? was; lock (pids) if (!pids.Remove(copy, out was)) return;
        try { using var p = Process.GetProcessById(was.Id); if ((p.StartTime.ToUniversalTime() - was.Born).Duration() < TimeSpan.FromSeconds(2)) { p.Kill(true); p.WaitForExit(10_000); } } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        // the program may live a moment longer than its shell; its port says when it is gone
        for (var i = 0; i < 200 && Taken(Ports[Array.IndexOf(Everything, copy)]); i++) Thread.Sleep(20);
        lock (pids) Save();
    }
    static bool Taken(int port) { try { using var c = new TcpClient(); return c.ConnectAsync(IPAddress.Loopback, port).Wait(200); } catch (AggregateException) { return false; } }
    public void KillAll() => Parallel.ForEach(Mine, Kill);

    /// <summary>Opening after a restore (SHELL-5), with the program itself; no copy may run.</summary>
    public async Task<(int Code, string Said)> Open(bool journalIsLost = false, bool till = false)
    {
        var log = Path.Combine(Folder, till ? "log-open-till.txt" : "log-open.txt");
        using var p = await Launch(till ? "till-a" : "a", log, journalIsLost ? ["open", "--journal-is-lost"] : ["open"], owner: true);
        await p.WaitForExitAsync(); return (p.ExitCode, ReadShared(log).Trim());
    }
    /// <summary>The missing steps, with the program itself (SHELL-9); the copies may run.</summary>
    public async Task<(int Code, string Said)> Migrate(string user = Pg.Builder)
    {
        var log = Path.Combine(Folder, "log-migrate.txt"); using var p = await Launch("a", log, ["migrate"], user: user);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await p.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { p.Kill(true); return (-1, "did not end: " + ReadShared(log).Trim()); }
        return (p.ExitCode, ReadShared(log).Trim());
    }
    public async Task<string> StateOf() => await Ask<bool>("select open from shell.gate") ? "open" : "shut, " + await Ask<string>("select why from shell.gate");
    /// <summary>The database lets nobody in and throws everybody out, as at a restart of it.</summary>
    public async Task DatabaseAway(bool away)
    {
        var a = await Pg.Admin(); await Pg.Sql(a, $"alter database {Database} allow_connections {(away ? "false" : "true")}");
        if (away) await Pg.Sql(a, $"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{Database}'");
    }
    /// <summary>The place of the journal can be read but not written.</summary>
    public void JournalAway(bool away) => new FileInfo(File.Path) { IsReadOnly = away }.Refresh();

    public Task Backup(string name = "copy") => Databases.Copy(Own, name, restore: false);
    /// <summary>Puts the copy in the place of the database, as a tired person would. The programs may even run.</summary>
    public Task Restore(string name = "copy") => Databases.Copy(Own, name, restore: true);

    public async Task Remove()
    {
        KillAll();
        if (System.IO.File.Exists(Named)) await Databases.Remove(Database);
        else foreach (var d in await Pg.Names($"select datname from pg_database where datname = '{Database}' or starts_with(datname, '{Database}_copy')")) Console.WriteLine($"{d} stays: nothing says that this place made it. Drop it by hand");
        for (var i = 0; ; i++) try { Directory.Delete(Folder, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 50) { await Task.Delay(100); }
    }
}
