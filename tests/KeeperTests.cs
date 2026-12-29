using System.Net;
using System.Text;
using Online.Contract;
using Online.Kit;
using Online.Shell;

namespace Online.Tests;

/// <summary>The journals lie with the keeper, a program of its own that could run on any other machine (SHELL-15).</summary>
public sealed class Keeper
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static KeeperPlace Place(Stack s, string name) => new(s.Address("keeper") + "/" + name, KeeperPlace.KeyOf(Convert.FromHexString(File.ReadAllText(Path.Combine(s.Folder, "keeper-keys", "keeper.key"))), Uri.UnescapeDataString(name)));

    [Fact] public async Task AwayIsNotLost()
    {
        await using var o = await Own.Make(keeper: true); var (c, s) = (new Client(o.Stack) { Patience = 0 }, o.Stack); var kim = await o.C.Enter("kim"); var lee = await o.C.Enter("lee"); Say.Yes(await c.Ban(kim.Account)); Assert.Contains("\"ban\"", File.ReadAllText(s.File.Path));
        s.Kill("keeper"); var r = Guid.NewGuid(); Say.Is(Refusals.JournalAway, await c.Ban(lee.Account, request: r)); Say.Is(Refusals.Banned, await c.Me(lee)); var ann = await o.C.Enter("ann"); Say.Yes(await c.Me(ann));      // the ban counts, the door stays open
        Assert.StartsWith("READY", await s.Start("keeper")); Say.Yes(await c.Ban(lee.Account, request: r)); Assert.Equal("open", await s.StateOf()); Assert.Equal(2, s.File.Read().Lines.Count(l => l.Act != null));
    }
    [Fact] public async Task RestoreFromTheOtherMachine()
    {
        await using var o = await Own.Make(keeper: true); var (c, s) = (o.C, o.Stack); var kim = await c.Enter("kim"); s.KillAll(); await s.Backup(); await s.StartAgain(); Say.Yes(await c.Ban(kim.Account));
        s.KillAll(); await s.Restore(); await s.StartAll(); Assert.Contains("old-copy", await s.StateOf()); foreach (var x in Stack.Copies) s.Kill(x);
        var (code, said) = await s.Open(); Assert.True(code == 0, said); await s.StartAgain(); Say.Is(Refusals.Banned, await c.TryEnter(new Person("kim")));
    }
    [Fact] public async Task OnlyGrows()
    {
        await using var o = await Own.Make(keeper: true, start: false); var s = o.Stack; Assert.StartsWith("READY", await s.Start("keeper")); using var p = Place(s, "journal"); var was = p.Read(0)!; Assert.True(p.There); Assert.Null(p.Read(was.Length + 1));
        Assert.Throws<IOException>(() => p.Append("no sum\n"u8.ToArray())); Assert.Throws<IOException>(() => p.Append(was[..^1])); Assert.Throws<IOException>(() => p.Create(was)); Assert.Equal(was, p.Read(0));
        Assert.Equal(2 * was.Length, p.Append(was)); using (var other = Place(s, "nothing")) { Assert.Throws<IOException>(() => other.There); Assert.Throws<IOException>(() => other.Append(was)); other.Create(was); File.Delete(Path.Combine(s.Folder, "nothing", "journal.txt")); Assert.True(other.Gone); }
        // a right sum alone makes no line; and the key of one journal opens no other
        foreach (var x in new[] { "null", "x", "[]", "{}", "{\"act\":{}}" }) Assert.Throws<IOException>(() => p.Append(System.Text.Encoding.UTF8.GetBytes(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(x)))[..16] + " " + x + "\n")));
        using (var thief = new KeeperPlace(s.Address("keeper") + "/till-journal", Convert.FromHexString(File.ReadAllText(Path.Combine(s.Keys, "keeper.key"))))) Assert.Contains("401", Assert.Throws<IOException>(() => thief.Create(was)).Message);
        // pieces: more than one of them, and an end that falls on a border
        var many = Enumerable.Repeat(was, KeeperPlace.Piece / was.Length + 9).SelectMany(x => x).ToArray(); p.Append(many); var whole = p.Read(0)!; Assert.Equal(File.ReadAllBytes(s.File.Path), whole); Assert.Equal(KeeperPlace.Piece, p.Read(whole.Length - KeeperPlace.Piece)!.Length); Assert.Empty(p.Read(whole.Length)!); was = whole;
        // its disk is away: that is no "gone"
        Directory.Move(Path.Combine(s.Folder, "journal"), Path.Combine(s.Folder, "journal-away")); Assert.Throws<IOException>(() => p.Gone); Directory.Move(Path.Combine(s.Folder, "journal-away"), Path.Combine(s.Folder, "journal")); Assert.Equal(was, p.Read(0));
        using (var bad = Place(s, "..%2Fkeys")) Assert.Throws<IOException>(() => bad.There);
        using var h = new HttpClient(); Assert.Equal(HttpStatusCode.Unauthorized, (await h.GetAsync(s.Address("keeper") + "/journal/from?at=0&most=9", Stop)).StatusCode);
        h.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Keeper " + File.ReadAllText(Path.Combine(s.Keys, "keeper.key"))); foreach (var how in new[] { HttpMethod.Delete, HttpMethod.Put, HttpMethod.Patch }) using (var q = new HttpRequestMessage(how, s.Address("keeper") + "/journal/append")) Assert.Equal(HttpStatusCode.MethodNotAllowed, (await h.SendAsync(q, Stop)).StatusCode);
    }
    /// <summary>The same story for the money: books put back from the lines on the other machine alone.</summary>
    [Fact] public async Task MoneyFromTheOtherMachine()
    {
        await using var o = await OwnTill.Make(keeper: true); var (t, s, kim) = (o.T, o.Stack, Guid.NewGuid()); s.KillAll(); await s.Backup(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l); await TillShared.Ready(t);
        await t.Bought(kim); var second = await t.Bought(kim); Say.Yes(await t.Spend(kim, "coat")); var was = (await t.Purse(kim)).Coins; s.KillAll(); await s.Restore(); if (Stack.Elsewhere == null) await s.Start("keeper");
        var (code, said) = await s.Open(till: true); Assert.True(code == 0, said); (code, said) = await s.Open(); Assert.True(code == 0, said); s.KillAll(); foreach (var l in await s.StartAll()) Assert.StartsWith("READY", l);
        var p = await t.Purse(kim); Assert.Equal(was, p.Coins); Assert.Single(p.Things); Assert.Equal("back", (await t.GiveBack(kim, second)).Ok.State); await TillShared.Sound(t);
    }
    /// <summary>The keeper is killed again and again while people are banned: every ban that was answered is in its file.</summary>
    [Fact] public async Task KilledInTheMiddle()
    {
        await using var o = await Own.Make(keeper: true, localKeeper: true); var s = o.Stack; var said = new System.Collections.Concurrent.ConcurrentBag<Guid>(); var people = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => o.C.Enter("p" + i)));
        using var run = new CrashRun(TimeSpan.FromMinutes(5)); var c = new Client(s) { Stop = run.Stop };
        async Task Restart()
        {
            for (var i = 0; i < 12; i++)
            {
                await Task.Delay(Random.Shared.Next(100, 700), run.Stop); s.Kill("keeper");
                var line = await s.Start("keeper", run.Stop, seconds: 60); Assert.True(line.StartsWith("READY"), "keeper restart: " + line);
            }
        }
        await run.Together(Restart, killer => Parallel.ForEachAsync(people, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = run.Stop }, async (p, stop) =>
        {
            for (; ; )
            {
                var r = Guid.NewGuid(); Say.Yes(await run.Answer(() => c.Ban(p.Account, request: r))); said.Add(r);
                await Task.Delay(100, stop); if (killer.IsCompleted) return;
                r = Guid.NewGuid(); Say.Yes(await run.Answer(() => c.Unban(p.Account, r))); said.Add(r);
                await Task.Delay(100, stop);
            }
        }));
        Assert.Equal("open", await s.StateOf()); var file = s.File.Read().Lines.Where(l => l.Act != null).Select(l => l.Act!.Id).ToHashSet(); Assert.All(said, r => Assert.Contains(r, file)); Assert.True(said.Count >= 40);
    }
}
