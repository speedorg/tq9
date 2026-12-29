using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

public sealed class Shape(Shared s) : Backend(s)
{
    static readonly string[] Order = ["Contract", "Shell", "Door", "Communities", "Pass", "Bans", "Travel", "Seats", "Deletion", "Front"];
    static IEnumerable<(string File, string Text)> Source(string folder) => Directory.GetFiles(Path.Combine(Pg.Root, folder), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Select(f => (Path.GetRelativePath(Pg.Root, f).Replace('\\', '/'), File.ReadAllText(f)));

    [Fact] public void ModulesPointDown()
    {
        foreach (var (file, text) in Source("src/Door").Where(f => f.File.Count(c => c == '/') == 3))
        {
            var mine = Array.IndexOf(Order, file.Split('/')[2]); Assert.True(mine > 0, file); Assert.Contains("namespace Online." + Order[mine], text);
            foreach (Match m in Regex.Matches(text, @"\bOnline\.(\w+)")) Assert.True(Array.IndexOf(Order, m.Groups[1].Value) <= mine, $"{file} uses {m.Value}, which is above it");
        }
    }
    [Fact] public void NoTableOfAnotherModule()
    {
        // a module writes only its own tables; two readings across the border are allowed by name
        foreach (var (file, text) in Source("src/Door").Where(f => f.File.Count(c => c == '/') == 3 && !f.File.Contains("/Front/")))
            foreach (Match m in Regex.Matches(text, @"(?:insert into|update|delete from|truncate) (shell|door|communities|pass|bans|travel|seats)\.")) Assert.True(string.Equals(m.Groups[1].Value, file.Split('/')[2], StringComparison.OrdinalIgnoreCase), $"{file} writes {m.Value}");
    }
    [Fact] public void NoClockInRules()
    {
        foreach (var (file, text) in Source("src/Door").Concat(Source("src/Shell")).Concat(Source("src/Till")).Where(f => f.File is not ("src/Shell/Settings.cs" or "src/Shell/Journal.cs"))) Assert.False(Regex.IsMatch(text, @"\b(DateTime|DateTimeOffset)\.(Utc)?Now\b|Guid\.NewGuid|RandomNumberGenerator|TickCount|Stopwatch|new Random|\bnow\(\)|gen_random_uuid(?!\(\)::text)"), file + " asks for time or luck by itself");
    }
    [Fact] public void NobodyIsCalled() { foreach (var (file, text) in Source("src/Door").Concat(Source("src/Shell")).Concat(Source("src/Till")).Where(f => f.File is not ("src/Shell/Place.cs" or "src/Door/Front/Purse.cs" or "src/Till/Shop.cs"))) Assert.False(Regex.IsMatch(text, @"HttpClient|WebRequest|TcpClient"), file + " speaks to somebody"); }     // DOOR-3; only the keeper of the journal, the till and the till's shop are spoken to, each in one file
    [Fact] public void LoginTablesFitTheirModel()
    {
        using var m = new Online.Door.Tables(new DbContextOptionsBuilder<Online.Door.Tables>().UseNpgsql("Host=nowhere").Options);
        static string Plain(string t) => t.Replace("\r", "").Trim(); Assert.Equal(Plain(m.Database.GenerateCreateScript()), Plain(File.ReadAllText(Path.Combine(Pg.Root, "db/001-login-tables.sql")).Split('\n', 2)[1]));
    }
    [Fact] public async Task ProgramCannotTouchJournalOrForm()
    {
        var line = Pg.With(await Pg.Admin(), Stack.Database, "door", Pg.Password("door"));
        foreach (var sql in new[] { "delete from shell.journal", "update shell.journal set body = '{}'", "truncate shell.journal", "update shell.journal set no = 1", "create table shell.x (i int)", "alter table door.account add x int", "drop table bans.ban_case", "create table pass.x (i int)", "create table public.x (i int)" })
        { var e = await Assert.ThrowsAsync<PostgresException>(() => Pg.Sql(line, sql)); Assert.Equal("42501", e.SqlState); }
    }
    [Fact] public void EveryRefusalIsListed()
    {
        var words = typeof(Refusals).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray(); Assert.Equal(words.Order(), Refusals.All.Order());
        var spec = File.ReadAllText(Path.Combine(Pg.Root, "SPEC.md")); foreach (var w in words) Assert.Contains("`" + w + "`", spec);
    }
    /// <summary>Every test the SPEC names exists. "Class.*" = the class has tests.</summary>
    [Fact] public void SpecNamesRealTests()
    {
        var all = GetType().Assembly.GetTypes().SelectMany(t => t.GetMethods().Where(m => m.GetCustomAttribute<FactAttribute>() != null).Select(m => t.Name + "." + m.Name)).ToArray();
        var named = File.ReadAllLines(Path.Combine(Pg.Root, "SPEC.md")).Where(l => Regex.IsMatch(l, @"^\| [A-Z]+-\d+ \|")).SelectMany(l => Regex.Matches(l.Split('|')[^2], @"`(\w+)\.(\w*\*?)`").Select(m => m.Groups[1].Value + "." + m.Groups[2].Value)).Distinct().ToArray();
        Assert.True(named.Length > 40); foreach (var n in named) Assert.True(all.Any(a => n.EndsWith('*') ? a.StartsWith(n[..^1]) : a == n), "SPEC names a test that is not there: " + n);
    }
}

public sealed class Start
{
    [Fact] public void ProgramFollowsItsDependencies()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var from = folder.CreateSubdirectory("build").FullName;
            foreach (var name in new[] { "Door", "Shell", "Contract", "Till", "PretendShop", "Keeper" })
                File.WriteAllText(Path.Combine(from, $"Online.{name}.dll"), name);
            var cache = Path.Combine(folder.FullName, "program");
            string Copy() => Path.GetDirectoryName(Stack.CopyProgram(from, cache))!;
            var library = Path.Combine(from, "library.dll"); var config = Path.Combine(from, "settings.json");
            File.WriteAllText(library, "one"); File.WriteAllText(config, "1");
            var first = Copy(); Assert.Equal(first, Copy());
            File.WriteAllText(library, "two");
            var second = Copy(); Assert.NotEqual(first, second); Assert.Equal("two", File.ReadAllText(Path.Combine(second, "library.dll")));
            File.WriteAllText(config, "2");
            var third = Copy(); Assert.NotEqual(second, third); Assert.Equal("2", File.ReadAllText(Path.Combine(third, "settings.json")));
            File.Move(config, Path.Combine(from, "other.json"));
            var last = Copy(); Assert.NotEqual(third, last); Assert.False(File.Exists(Path.Combine(last, "settings.json")));
            // what somebody left behind half way is made again
            File.Delete(Path.Combine(last, "Online.Door.dll")); var half = Directory.CreateDirectory(last + "." + Environment.ProcessId); File.WriteAllText(Path.Combine(half.FullName, "library.dll"), "half");
            Assert.Equal(last, Copy()); Assert.Equal("two", File.ReadAllText(Path.Combine(last, "library.dll"))); Assert.True(File.Exists(Path.Combine(last, "Online.Door.dll")));
            var other = folder.CreateSubdirectory("other").FullName;
            File.Copy(Path.Combine(from, "Online.Door.dll"), Path.Combine(other, "Online.Door.dll"));
            Assert.True(File.Exists(Stack.CopyProgram(other, cache)));
            Assert.True(File.Exists(Path.Combine(last, "Online.Door.dll")));
        }
        finally { folder.Delete(true); }
    }

    [Fact] public async Task RefusesBadKeys()
    {
        await using var o = await Own.Make(start: false); var s = o.Stack; var f = Path.Combine(s.Keys, "hash.key"); var good = File.ReadAllText(f);
        async Task Wrong(string? text, string says) { if (text == null) File.Delete(f); else File.WriteAllText(f, text); var said = await s.Start("a"); Assert.StartsWith("REFUSED TO START", said); Assert.Contains(says, said); }
        await Wrong(null, "missing"); await Wrong("abcd", "2 bytes"); await Wrong(new string('0', 64), "example"); await Wrong("hello", "hexadecimal"); await Wrong(File.ReadAllText(Path.Combine(s.Keys, "seal.key")), "the same as");
        File.WriteAllText(f, good); var pem = Path.Combine(s.Keys, "token.pem"); var was = File.ReadAllText(pem); File.Delete(pem); Assert.Contains("token.pem is missing", await s.Start("a")); File.WriteAllText(pem, "-----BEGIN PRIVATE KEY-----\nabcd\n-----END PRIVATE KEY-----"); Assert.Contains("token.pem cannot be read", await s.Start("a")); File.WriteAllText(pem, was);
        s.More["Real"] = ""; Assert.StartsWith("REFUSED TO START", await s.Start("a")); s.More.Remove("Real"); s.More["SweepSeconds"] = "0"; Assert.Contains("SweepSeconds", await s.Start("a")); s.More.Remove("SweepSeconds"); Assert.StartsWith("READY", await s.Start("a"));
    }
    [Fact] public async Task ForRealWithoutTestDoors()
    {
        await using var o = await Own.Make(new() { ["Real"] = "true" }, start: false); Assert.Contains("name of a test place", await o.Stack.Start("a"));
        o.Stack.More["World"] = "one"; o.Stack.More["BehindProxy"] = "true"; foreach (var l in await o.Stack.StartAll()) Assert.StartsWith("READY", l);
        using var h = new HttpClient(); h.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https"); var c = new Client(o.Stack, h) { Patience = 12 };
        Say.Is(Refusals.BadRequest, await c.Token(new() { ["grant_type"] = Grants.Test, ["name"] = "kim" })); Say.Is(Refusals.TicketBad, await c.TryEnter(new Person("kim"))); Say.Is(Refusals.BadRequest, await c.Post<Yes>("/staff/clock?seconds=5")); Assert.DoesNotContain(await c.Get<string[]>("/staff/requests") is { Value: { } v } ? v : [], r => r.Contains("clock"));
    }
}

public sealed class Trace(Shared s) : Backend(s)
{
    [Fact] public async Task FromTheCallToTheCommitWithoutSecrets()
    {
        var c = (await C.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge; var p = new Person(Name()); var ticket = C.Ticket(p.Login, c); var a = Client.Keep(p, await C.WithTicket(ticket)); Say.Yes(a);
        var city = await C.NewCity(p); Say.Yes(await city.Alive()); var account = (await C.Me(p)).Ok.Account; var ban = await C.Ban(account); Say.Yes(ban); await Task.Delay(1500);
        var tree = Traces.Tree(Stack.Traces, a.Trace); foreach (var part in new[] { "/v1/token 200", "used_challenge", "INSERT INTO door.\"OpenIddictTokens\"", "commit" }) Assert.Contains(part, tree);
        Assert.Contains("journal to disk", string.Join("\n", Traces.All(Stack.Traces).Select(x => x.Name)));
        var all = string.Concat(Directory.GetFiles(Stack.Traces).Select(f => { using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd(); })) + string.Concat(Stack.Copies.Select(x => { using var r = new StreamReader(new FileStream(Stack.Log(x), FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd(); }));
        foreach (var secret in new[] { p.Login, p.Access, p.Refresh, p.Access.Split('.')[2], ticket, city.Key, Stack.StaffKey, Pg.Password("door"), account }) Assert.DoesNotContain(secret, all);
    }
}
