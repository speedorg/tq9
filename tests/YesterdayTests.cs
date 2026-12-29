using System.Text.Json;
using System.Text.RegularExpressions;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>SHELL-19: the program of yesterday (the commit this one is based on) runs on the database of today beside the program of today, and can take over again. Only in its own part: tools/check.sh yesterday.</summary>
public sealed class Yesterday
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static string N(string n) => n + "-" + Guid.NewGuid().ToString("N")[..8];
    static async Task Ready(Stack s, params string[] copies) { foreach (var copy in copies) { var said = await s.Start(copy); Assert.True(said.StartsWith("READY") && (copy == "shop" || said.EndsWith(" open")), $"{copy}: {said}"); } }
    /// <summary>The sources yesterday's program was built from.</summary>
    static string Before { get { var d = new DirectoryInfo(Stack.Yesterday ?? throw new InvalidOperationException("ONLINE_YESTERDAY is not set: tools/check.sh yesterday")); while (!File.Exists(Path.Combine(d.FullName, "Online.slnx"))) d = d.Parent!; return d.FullName; } }
    static string Source(string root, string folder) => string.Concat(Directory.GetFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")).Select(File.ReadAllText));
    /// <summary>A field yesterday's program has no name for would be left out without a word when it reads the journal.</summary>
    static void FieldsAreKnown(Online.Shell.JournalFile file, string folder)
    {
        var source = Source(Before, folder); var all = Names(@"record \w+\(([^;]*);"); HashSet<string> Names(string record) => [.. Regex.Matches(source, record).SelectMany(m => Regex.Matches(m.Groups[1].Value, @"\w+").Select(x => x.Value.ToLowerInvariant()))];
        var acts = file.Read().Lines.Where(l => l.Act != null).Select(l => l.Act!).ToArray(); Assert.True(acts.Length > 10);
        foreach (var kind in acts.GroupBy(a => a.Kind))
        {
            // the fields of the record this very kind is read into; what lies deeper has to have a name somewhere
            var into = Regex.Match(source, $@"case ""{kind.Key}"":[^\n]*?(?:Of<|typeof\()(\w+)"); var known = into.Success ? Names($@"record {into.Groups[1].Value}\(([^;]*);") : all; Assert.True(known.Count > 0, kind.Key);
            foreach (var a in kind) Look(a.Body, known, kind.Key);
        }
        void Look(JsonElement e, HashSet<string> known, string at)
        {
            if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Look(x, known, at);
            if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) { Assert.True(known.Contains(p.Name.ToLowerInvariant()), $"{at}.{p.Name}: yesterday's program does not know this field. Read it now, and write it in the next release"); Look(p.Value, all, at + "." + p.Name); }
        }
    }
    /// <summary>What differs and may: "+ Online.Till.GiftEntry.Text: System.String" is read and not yet written, "- ..." yesterday's program can do without. What yesterday's knows by now can be taken out at any time.</summary>
    static readonly string[] Agreed = ["+ Online.Communities.CloseEntry", "+ Online.Till.AskedEntry.Country: System.String?", "+ Online.Till.AskedEntry.Currency: System.String?", "+ Online.Till.AskedEntry.PriceNo: System.Int64?", "+ Online.Till.BackEntry.Charged: System.DateTimeOffset?", "+ Online.Till.BackEntry.Tax: System.Int64?", "+ Online.Till.BackEntry.Why: System.String?", "+ Online.Till.FailedEntry", "+ Online.Till.HoldEntry.Ends: System.String[]?", "+ Online.Till.HoldEntry.Said: System.String?", "+ Online.Till.LockEntry", "+ Online.Till.PaidEntry.Back: System.Boolean?", "+ Online.Till.PaidEntry.Charged: System.DateTimeOffset?", "+ Online.Till.PaidEntry.Tax: System.Int64?", "+ Online.Till.FoundEntry", "+ Online.Till.UnlockEntry", "+ Online.Till.AgainEntry", "+ Online.Till.CommonEntry", "+ Online.Till.JoinedEntry", "+ Online.Till.LeftEntry", "+ Online.Till.ShareOf", "+ Online.Till.VoidEntry"];
    static string Coins(PurseAnswer p) => Json1(new { p.Coins, p.Frozen, Things = p.Things.Select(x => (x.Id, x.Thing, x.Coins, x.Since.UtcTicks).ToString()), Orders = p.Orders.Select(x => (x.Order, x.Pack, x.Coins, x.Cents, x.State, x.Hold, x.Made.UtcTicks).ToString()) });
    static string Json1<T>(T x) => JsonSerializer.Serialize(x);

    /// <summary>What must be the same whoever is asked.</summary>
    sealed record Truth(Person Kim, Person Bad, Person Gone, City City, string Number, Land Land, string Call) { public string Purse = "", Stays = ""; }

    /// <summary>A bit of everything: begun at one copy, gone on with at the other. So each reads what the other one wrote.</summary>
    static async Task<Truth> Together(Stack s, int one, int two, bool prices = false)
    {
        var (a, b) = (new Client(s) { Patience = 12, Only = Stack.Copies[one] }, new Client(s) { Patience = 12, Only = Stack.Copies[two] }); var t = new Shopping(s);
        // log-in, and the session goes on at the other one; also what comes out of it
        var kim = await a.Enter(N("kim")); Say.Yes(await b.Me(kim)); Say.Yes(Client.Keep(kim, await b.Again(kim.Refresh))); Say.Yes(await a.Me(kim)); Say.Yes(await a.TryEnter(kim)); Assert.Equal(kim.Account, (await b.Enter(kim.Login)).Account);
        // a city of the one, a pass of the other
        var owner = await a.Enter(N("owner")); var city = await a.NewCity(owner); Say.Yes(await b.Post<AliveAnswer>("/v1/alive", new AliveAsk(7777, 1, 64, "0.1", null), city.Auth)); await city.Listen(); var pass = (await b.Pass(kim, city.Id)).Ok; Assert.Null(city.Join(kim, pass.Pass)); Assert.Equal(pass.Person, (await a.Pass(kim, city.Id)).Ok.Person);
        // a ban at the one shuts out at the other, and the other can lift it
        var bad = await b.Enter(N("bad")); _ = (await b.Pass(bad, city.Id)).Ok; Say.Yes(await a.Ban(bad.Account)); Say.Is(Refusals.Banned, await b.Me(bad)); Say.Yes(await b.Unban(bad.Account)); Say.Yes(await a.TryEnter(bad)); Say.Yes(await b.Ban(bad.Account)); Say.Is(Refusals.Banned, await a.TryEnter(bad)); Assert.Equal(3, (await city.Listen()).Orders.Length);
        // one who goes
        var gone = await b.Enter(N("gone")); _ = (await a.Pass(gone, city.Id)).Ok; Say.Yes(await b.Delete(gone)); Assert.NotEqual(gone.Account, (await a.Enter(gone.Login)).Account);
        // a second player on the sofa: the code of the one, looked at and confirmed at the other
        var sofa = new Sofa(a, owner); _ = (await sofa.Show(city)).Ok; Assert.Equal(city.Id, (await b.Look(kim, sofa.Code)).Ok.Community); Say.Yes(await b.Confirm(kim, sofa.Code)); var seat = (await sofa.Fetch()).Ok; Assert.Equal(pass.Person, seat.Person); Assert.Null(city.Gate.TakeKeys(seat.Keys!)); Assert.Null(sofa.Sit(city, seat.Pass!));
        // coins: ordered at the one till, paid at the other, spent, given back, and a present
        var who = Guid.Parse(kim.Account); var (x, y) = (Stack.Tills[one], Stack.Tills[two]); await TillShared.Ready(t);
        async Task<string> Bought() { var o = (await t.Send<OrderAnswer>("/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499), who, x)).Ok.Order; await t.Agree(o); Assert.Equal("paid", (await t.Send<OrderAnswer>("/v1/purse/finish", new OrderAsk(o), who, y)).Ok.State); return o; }
        // by the price table: made by today's till, finished by whoever comes
        if (prices) { var o = (await t.Send<OrderAnswer>("/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), null, 100, 100, "EUR"), who, x)).Ok.Order; await t.Agree(o); Assert.Equal("paid", (await t.Send<OrderAnswer>("/v1/purse/finish", new OrderAsk(o), who, y)).Ok.State); }
        await Bought(); var back = await Bought(); await Bought(); Say.Yes(await t.Send<SpendAnswer>("/v1/purse/spend", new SpendAsk(Guid.NewGuid().ToString(), "hat", 300), who, y)); Say.Yes(await t.Send<OrderAnswer>("/v1/purse/give-back", new OrderAsk(back), who, x));
        Say.Yes(await t.Send<OrderAnswer>("/staff/till/gift", new GiftAsk(Guid.NewGuid().ToString(), kim.Account, 50, "tester", "for him"), null, y)); await TillShared.Until(async () => (await t.Purse(who)).Orders.Count(o => o.State == "back") == 1, "one order is back");
        Say.Yes(await a.As<OrderAnswer>(kim, "/v1/purse/buy", new BuyAsk(Guid.NewGuid().ToString(), "small", 499))); Assert.Equal(prices ? 850 : 750, (await b.As<PurseAnswer>(kim, "/v1/purse")).Ok.Coins);
        // a trip: asked at the one, answered at the other, home again and away once more
        var l = await Land.Make(a, 1, 2, 2); Task<Said<T>> Trip<T>(Client c, int town, string path, object ask) => c.Post<T>("/v1/trips/" + path, ask, l.Doors[town].Auth); var call = "";
        async Task Goes(Client first, Client then, long number)
        {
            call = Guid.NewGuid().ToString(); Assert.Equal("open", (await Trip<CallAnswer>(first, 0, "leave", new LeaveAsk(call, l.Doors[1].Id, Lives.L1, [new(l.Person(0, 0), number)]))).Ok.State);
            Assert.Equal("yes", (await Trip<CallAnswer>(then, 1, "reserve", new ReserveAsk(l.Doors[0].Id, call, Lives.L1, true))).Ok.State);
        }
        await Goes(a, b, 1); Assert.Equal("yes", (await Trip<CallAnswer>(a, 1, "return", new ReturnAsk(Guid.NewGuid().ToString(), Lives.L1, [new(l.Person(0, 1), 2, l.Doors[0].Id)]))).Ok.State);
        Assert.Equal(2, Assert.Single((await Trip<WorkAnswer>(b, 0, "work", new WorkAsk(Lives.L1))).Ok.Back).Number); await Goes(b, a, 3);
        // the word a city gives every hour
        foreach (var (c, n) in new[] { (a, 1), (b, 2) }) Say.Yes(await c.Post<Yes>("/v1/word", new WordAsk(Lives.L1, n, n, Guid.NewGuid().ToString("N")), l.Doors[0].Auth));
        var truth = new Truth(kim, bad, gone, city, pass.Person, l, call); (truth.Purse, truth.Stays) = await Sees(s, truth); return truth;
    }
    static async Task<(string, string)> Sees(Stack s, Truth t) => (Coins((await new Client(s) { Patience = 12 }.As<PurseAnswer>(t.Kim, "/v1/purse")).Ok), Json1((await new Client(s) { Patience = 12 }.As<StaysAnswer>(t.Land.Players[0], "/v1/trips/where")).Ok.Stays.Select(x => (x.Home, x.At, x.Number, x.CalledHome).ToString())));
    /// <summary>Everything that was answered with yes is still so, after everybody had to log in again.</summary>
    /// <param name="card">A number in a city where he never travelled is in no journal: a copy from before it gives him another one.</param>
    static async Task Holds(Stack s, Truth t, bool card = true)
    {
        var c = new Client(s) { Patience = 12 }; Say.Is(Refusals.Banned, await c.TryEnter(t.Bad)); Say.Yes(await c.TryEnter(t.Kim)); Say.Yes(await c.TryEnter(t.Land.Players[0])); foreach (var p in new[] { t.Kim, t.Land.Players[0] }) Assert.Equal(p.Account, (await c.Me(p)).Ok.Account); Assert.NotEqual(t.Gone.Account, (await c.Enter(t.Gone.Login)).Account);
        var number = (await c.Pass(t.Kim, t.City.Id)).Ok.Person; if (card) Assert.Equal(t.Number, number); Assert.Equal((t.Purse, t.Stays), await Sees(s, t));
    }

    [Fact] public async Task BesideToday()
    {
        var s = await Stack.Make("t" + Guid.NewGuid().ToString("N")[..8], till: true, yesterday: true); await using var o = new Own { Stack = s, C = new Client(s) { Patience = 12 } };
        // yesterday: both copies are old, and the place is full of what they wrote
        await Ready(s, ["shop", .. Stack.Copies, .. Stack.Tills]); var first = await Together(s, 0, 1); s.KillAll(); await s.Backup(); await Ready(s, ["shop", .. Stack.Copies, .. Stack.Tills]); await Holds(s, first);

        // the steps of today come while they serve
        using var over = new CancellationTokenSource(); var played = 0; var slowest = TimeSpan.Zero; var playing = Task.Run(async () => { var c = new Client(s); while (!over.IsCancellationRequested) { var w = System.Diagnostics.Stopwatch.StartNew(); var p = new Person(N("player")); Say.Yes(await c.TryEnter(p)); Say.Yes(await c.Me(p)); played++; if (w.Elapsed > slowest) slowest = w.Elapsed; } }, Stop);
        await Later.Until(() => Task.FromResult(played > 0 || playing.IsCompleted)); slowest = TimeSpan.Zero; s.Older = []; var (code, said) = await s.Migrate(); await over.CancelAsync(); await playing; Assert.True(code == 0 && slowest.TotalSeconds < 6, $"{said}; the slowest player took {slowest}"); await Holds(s, first); await s.Backup("copy_after");

        // one copy after the other is replaced: for a while there is one of each, and each goes on with what the other one began
        s.Kill("b"); s.Kill("till-b"); await Ready(s, "b", "till-b"); await Holds(s, first); var second = await Together(s, 0, 1); var third = await Together(s, 1, 0, prices: true); foreach (var t in new[] { first, second, third }) await Holds(s, t);

        // the new one was no good, and the database is lost: the program of yesterday opens a copy from after the steps, and one from before them, with the journal of today
        FieldsAreKnown(s.File, "src/Door"); FieldsAreKnown(s.TillFile, "src/Till"); s.Older = [.. Stack.Copies, .. Stack.Tills];
        foreach (var copy in new[] { "copy_after", "copy" })
        {
            s.KillAll(); await s.Restore(copy); foreach (var till in new[] { false, true }) { (code, said) = await s.Open(till: till); Assert.True(code == 0, $"yesterday's program does not open {copy}: {said}"); }
            await Ready(s, ["shop", .. Stack.Copies, .. Stack.Tills]); foreach (var t in new[] { first, second, third }) await Holds(s, t, t == first); await TillShared.Ready(new(s)); if (copy == "copy_after") await TillShared.Sound(new(s));       // the other one has no tables of today's: there yesterday's own check has looked
        }
        // and today's once more: it opens the copy from before the steps, with everything both have written
        s.Older = []; s.KillAll(); await s.Restore("copy"); (code, said) = await s.Migrate(); Assert.True(code == 0, said);
        foreach (var till in new[] { false, true }) { (code, said) = await s.Open(till: till); Assert.True(code == 0, "today's program does not open the copy: " + said); }
        await Ready(s, ["shop", .. Stack.Copies, .. Stack.Tills]); foreach (var t in new[] { first, second, third }) await Holds(s, t, t == first); await Together(s, 0, 1, prices: true); await TillShared.Sound(new(s));
    }

    /// <summary>A new kind of act is read one release before it is written: else yesterday's program cannot open after a restore. It rightly does not guess what an act means that it does not know.</summary>
    [Fact] public void KindsAreReadBeforeTheyAreWritten()
    {
        foreach (var (folder, reader) in new[] { ("src/Door", "src/Door/Front/Restore.cs"), ("src/Till", "src/Till/Reading.cs") })
        {
            var read = Kinds(Path.Combine(Before, reader));
            var source = Source(Pg.Root, folder);
            var written = Regex.Matches(source, @"\.Journal\s*\(\s*""(\w+)""\s*,").Select(m => m.Groups[1].Value).ToArray(); Assert.Equal(Regex.Count(source, @"\.Journal\s*\("), written.Length); Assert.True(written.Length > 8);          // a kind that stands in no text here could not be looked at
            Assert.True(written.All(read.Contains), $"{folder} writes what the program of yesterday cannot read: {string.Join(", ", written.Distinct().Where(k => !read.Contains(k)))}. Read it now, and write it in the next release");
            Assert.DoesNotMatch(@"\.Journal\s*\(\s*""\w+""\s*,\s*new\s*\{", source);
            Assert.Empty(read.Except(Kinds(Path.Combine(Pg.Root, reader))));                       // what yesterday's has written, today's can read
        }
        var (old, now) = (KeptForm.Of(Stack.Yesterday!), KeptForm.Of(AppContext.BaseDirectory)); Assert.True(old.Count > 25);
        Assert.Empty(KeptForm.Differences(old, now).Except(Agreed));       // read a new field first and name it in Agreed; write it in the next release
    }
    static HashSet<string> Kinds(string reader)
    {
        var text = File.ReadAllText(reader); var from = text.IndexOf("switch (a.Kind)"); Assert.True(from > 0, reader);
        var read = Regex.Matches(text[from..], @"case ((""\w+""( or )?)+):").SelectMany(m => Regex.Matches(m.Groups[1].Value, @"\w+(?="")").Select(k => k.Value)).ToHashSet(); Assert.True(read.Count > 8, reader); return read;
    }
}
