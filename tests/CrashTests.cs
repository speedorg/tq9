using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;

namespace Online.Tests;

public sealed class Journal(Shared s) : Backend(s)
{
    [Fact] public async Task AwaySaysSoAndNewsWait()
    {
        await using var o = await Own.Make(); var c = o.C; var p = await c.Enter(Name()); var city = await c.NewCity(await c.Enter(Name())); _ = (await c.Pass(p, city.Id)).Ok; var request = Guid.NewGuid();
        o.Stack.JournalAway(true);
        try
        {
            Say.Is(Refusals.JournalAway, await c.Ban(p.Account, null, request)); Say.Is(Refusals.Banned, await c.Me(p));             // it counts at once
            Assert.Empty((await city.Read("0")).Orders); Say.Is(Refusals.JournalAway, await c.Ban(p.Account, null, request));          // but nobody is told a number that a restore could give away again
            Say.Yes(await c.TryEnter(new Person(Name())));                                                                              // everything else goes on
        }
        finally { o.Stack.JournalAway(false); }
        Say.Yes(await c.Ban(p.Account, null, request)); Assert.Single((await city.Read("0")).Orders); Assert.Single(o.Stack.File.Read().Lines, l => l.Act?.Kind == "ban");
    }
    [Fact] public async Task GoneIsNoYes()
    {
        await using var o = await Own.Make(); var p = await o.C.Enter(Name()); File.Delete(o.Stack.File.Path); var a = await o.C.Ban(p.Account); Assert.True(a.Refusal is Refusals.JournalAway or Refusals.Shut, "said " + (a.Refusal ?? "yes"));
    }
    [Fact] public async Task NoStoreNumber()
    {
        var p = await C.Enter("76561198" + Random.Shared.Next(100_000_000, 999_999_999)); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Unban(p.Account)); Say.Yes(await C.Delete(await Again(p)));
        using var r = new StreamReader(new FileStream(Stack.File.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); var text = await r.ReadToEndAsync();
        Assert.Contains(p.Account, text); Assert.DoesNotContain(p.Login, text); Assert.Equal(0, await Stack.Ask<long>($"select count(*) from shell.journal j where strpos(j::text, '{p.Login}') > 0"));
        async Task<Person> Again(Person x) { Say.Yes(await C.TryEnter(x)); return x; }
    }
    [Fact] public async Task TornAndDoubledLines()
    {
        await using var o = await Own.Make(); var c = o.C; var p = await c.Enter(Name()); var q = await c.Enter(Name()); await o.Stack.Backup(); await o.Stack.StartAgain(); Say.Yes(await c.Ban(p.Account)); o.Stack.KillAll();
        var lines = File.ReadAllLines(o.Stack.File.Path); var ban = lines.Last(l => l.Contains("\"ban\"")); File.AppendAllText(o.Stack.File.Path, ban + "\n" + ban[..60]);
        await o.Stack.StartAgain(); Say.Yes(await c.Ban(q.Account)); Assert.Equal("open", await o.Stack.StateOf()); o.Stack.KillAll();
        // damage: with the copy that does not know the act nothing else would tell, neither at a start nor at the opening by hand
        var whole = File.ReadAllText(o.Stack.File.Path); File.WriteAllText(o.Stack.File.Path, whole.Replace("cheating", "cheatinG") + "abc\n"); var damaged = whole.Split('\n').Count(l => l.Contains("cheating")) + 2;
        await o.Stack.Restore(); await o.Stack.StartAgain(); Assert.Equal("shut, journal-damaged", await o.Stack.StateOf()); o.Stack.KillAll();
        // lines nobody can read, and it is not known what they were; the torn one stands whole further down
        var (code, said) = await o.Stack.Open(); Assert.True(code == 4 && said.Contains("journal-damaged: " + damaged), said);
        File.WriteAllText(o.Stack.File.Path, whole + "abc\n"); (code, said) = await o.Stack.Open(journalIsLost: true); Assert.True(code == 0 && said.Contains("2 acts replayed"), said);
        // accepted once; but damage that comes later in the old part of the file is new damage
        await o.Stack.StartAgain(); Assert.Equal("open", await o.Stack.StateOf()); o.Stack.KillAll(); var kept = File.ReadAllText(o.Stack.File.Path); File.WriteAllText(o.Stack.File.Path, kept.Replace("cheating", "cheatinG"));
        await o.Stack.Restore(); await o.Stack.StartAgain(); Assert.Equal("shut, journal-damaged", await o.Stack.StateOf()); o.Stack.KillAll(); File.WriteAllText(o.Stack.File.Path, kept); Assert.Equal(0, (await o.Stack.Open()).Code); await o.Stack.StartAgain(); Say.Is(Refusals.Banned, await c.TryEnter(p)); Say.Is(Refusals.Banned, await c.TryEnter(q));
    }
}

/// <summary>Yesterday's copy goes live. Each test has a backend of its own.</summary>
public abstract class RestoreBase
{
    protected static string N(string n) => n + "-" + Guid.NewGuid().ToString("N")[..8];
    protected static async Task OpenAgain(Own o, int replayed, bool lost = false)
    {
        o.Stack.KillAll(); var (code, said) = await o.Stack.Open(lost); Assert.True(code == 0 && said.Contains($"{replayed} acts replayed"), said); await o.Stack.StartAgain(); Assert.Equal("open", await o.Stack.StateOf());
    }
}
public sealed class Restore : RestoreBase
{
    [Fact] public async Task WholeStory()
    {
        await using var o = await Own.Make(); var (c, s) = (o.C, o.Stack);
        var owner = await c.Enter(N("owner")); var city = await c.NewCity(owner); var closed = await c.NewCity(owner); var moved = await c.NewCity(owner); var movedTo = City.NewKey(); await city.Listen();
        var kim = await c.Enter(N("kim")); var lee = await c.Enter(N("lee")); var ann = await c.Enter(N("ann")); var bob = await c.Enter(N("bob"));
        var kims = (await c.Pass(kim, city.Id)).Ok.Pass; var lees = (await c.Pass(lee, city.Id)).Ok.Pass; var anns = (await c.Pass(ann, city.Id)).Ok.Pass; _ = (await c.Pass(bob, city.Id)).Ok;
        Say.Yes(await c.Ban(bob.Account)); await city.Listen(); s.KillAll(); await s.Backup(); await s.StartAgain();

        // after the copy: Kim is banned, freed, banned again; Lee deletes himself; Ann is banned and freed; Bob is freed; the server key changes; the other city closes; Dan is new and comes in
        Say.Yes(await c.Ban(kim.Account)); Say.Yes(await c.Unban(kim.Account)); Say.Yes(await c.Ban(kim.Account)); Say.Yes(await c.Delete(lee)); Say.Yes(await c.Ban(ann.Account)); Say.Yes(await c.Unban(ann.Account)); Say.Yes(await c.Unban(bob.Account));
        var oldKey = city.Key; city.Key = (await c.NewKey(owner, city.Id)).Ok.Key!; Say.Yes(await c.As<Yes>(owner, "/v1/communities/close", new CommunityAsk(closed.Id))); _ = (await c.NewKey(owner, moved.Id, open: movedTo.Open)).Ok;
        var dan = await c.Enter(N("dan")); await city.Listen(); var dans = (await c.Pass(dan, city.Id)).Ok.Pass; Assert.Null(city.Join(dan, dans)); var heard = long.Parse(city.Gate.After);

        // the copy is put back while the programs run: they notice within a second or two; and at a start
        var number = (await c.Post<ChallengeAnswer>("/v1/challenge")).Ok.Challenge; var used = c.Ticket(owner.Login, number); Say.Yes(await c.WithTicket(used));
        await Task.Delay(2500);                                          // so both copies have read the whole journal
        await s.Restore(); await Later.Until(async () => await s.StateOf() == "shut, old-copy", 8); foreach (var copy in Stack.Copies) await Later.Until(async () => (await c.Me(owner, copy)).Refusal == Refusals.Shut, 8);
        await s.StartAgain(); Say.Is(Refusals.Shut, await c.TryEnter(kim)); Say.Is(Refusals.Shut, await c.Get<string>("/v1/servers")); Say.Is(Refusals.Shut, await c.Ban(ann.Account)); Assert.False((await c.Get<WellAnswer>("/v1/well")).Ok.Open);

        await OpenAgain(o, 10);
        Say.Is(Refusals.TicketBad, await c.WithTicket(used));                                        // the copy does not know that it was used
        Say.Is(Refusals.SessionOver, await c.Me(owner)); Say.Is(Refusals.SessionOver, await c.Again(ann.Refresh)); Say.Yes(await c.TryEnter(owner));                  // everybody logs in again
        Assert.Equal(movedTo.Open, (await c.Pass(owner, moved.Id)).Ok.City);
        Say.Is(Refusals.Banned, await c.TryEnter(kim)); Say.Yes(await c.TryEnter(ann)); Say.Yes(await c.TryEnter(bob)); Assert.NotEqual(lee.Account, (await c.Enter(lee.Login)).Account);   // the last word counts
        var key = city.Key; city.Key = oldKey; Say.Is(Refusals.BadKey, await city.Alive()); city.Key = key; Say.Yes(await city.Alive()); Say.Is(Refusals.BadKey, await closed.Alive());
        var news = await city.Listen(); Assert.All(news.Orders, n => Assert.True(n.N > heard)); Assert.Equal(7, news.Orders.Length);
        Assert.Equal(Refusals.PassRenew, city.Join(dan, dans)); Assert.Equal(Refusals.PassRenew, city.Join(ann, anns)); Say.Yes(await c.TryEnter(dan)); Assert.Null(city.Join(dan, (await c.Pass(dan, city.Id)).Ok.Pass)); Assert.Null(city.Join(ann, (await c.Pass(ann, city.Id)).Ok.Pass));

        // the same copy a second time, and the number beside the keys is gone: a higher life again, nothing lost, also not what happened since
        Say.Yes(await c.Ban(ann.Account)); await city.Listen(); heard = long.Parse(city.Gate.After); s.KillAll(); await s.Restore(); await s.StartAgain(); Assert.Equal("shut, old-copy", await s.StateOf());
        File.Delete(Path.Combine(s.Keys, "life.txt")); await OpenAgain(o, 11); Say.Is(Refusals.Banned, await c.TryEnter(ann)); Say.Is(Refusals.Banned, await c.TryEnter(kim)); Say.Yes(await c.TryEnter(bob)); Assert.Equal(2, (await c.Get<WellAnswer>("/v1/well")).Ok.Life);
        news = await city.Listen(); Assert.Equal(8, news.Orders.Length); Assert.All(news.Orders, n => Assert.True(n.N > heard));
        // and opening twice without need does no harm
        await OpenAgain(o, 0); Say.Is(Refusals.Banned, await c.TryEnter(ann));
    }
}
public sealed class RestoreOld : RestoreBase
{
    [Fact] public async Task WhatTheCopyDoesNotKnow()
    {
        await using var o = await Own.Make(); var (c, s) = (o.C, o.Stack); var owner = await c.Enter(N("owner")); var city = await c.NewCity(owner); var lee = await c.Enter(N("lee")); s.KillAll(); await s.Backup(); await s.StartAgain();
        // after the copy: Lee gets his first number there and deletes himself; a new signing key comes and the old one goes
        var number = (await c.Pass(lee, city.Id)).Ok.Person; Say.Yes(await c.Delete(lee)); s.NewKey(Kinds.Pass, "k2"); s.WithdrawKey("k1"); s.KillAll(); await s.Restore(); await OpenAgain(o, 1);
        Assert.Contains((await city.Read("0")).Orders, n => n.Kind == NewsKinds.Gone && n.Who == number); Say.Yes(await c.TryEnter(owner)); await city.Listen(); Assert.Null(city.Join(owner, (await c.Pass(owner, city.Id)).Ok.Pass));
    }
    [Fact] public async Task BanFindsTheAccountTheCopyKnows()
    {
        // the older copy knows him under another number than the one that was banned
        await using var o = await Own.Make(); var (c, s) = (o.C, o.Stack); var kim = await c.Enter(N("kim")); s.KillAll(); await s.Backup(); await s.StartAgain(); await s.Sql($"delete from door.account where \"Id\" = '{kim.Account}'; update door.login_hash set now_account = null");
        var again = await c.Enter(kim.Login); Assert.NotEqual(kim.Account, again.Account); Say.Yes(await c.Ban(again.Account)); s.KillAll(); await s.Restore(); await OpenAgain(o, 1); Say.Is(Refusals.Banned, await c.TryEnter(kim)); Say.Yes(await c.Unban(again.Account)); Say.Yes(await c.TryEnter(kim));
    }
    [Fact] public async Task JournalLostTwice()
    {
        // without the journal nobody knows how many lives there were: the same number must not come again
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll(); await s.Backup(); var lives = new List<long>();
        for (var i = 0; i < 2; i++) { s.KillAll(); await s.Restore(); File.Delete(s.File.Path); await OpenAgain(o, 0, lost: true); lives.Add((await o.C.Get<WellAnswer>("/v1/well")).Ok.Life); }
        Assert.True(lives[0] > 1000 && lives[1] > lives[0], string.Join(" ", lives));
    }
    [Fact] public async Task OldCopyBetweenTwoLooks()
    {
        // the same without chance: every number in the copy is what this program saw a moment ago, only the database is another one
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll(); await using var db = NpgsqlDataSource.Create(await s.AdminLine()); var (work, set) = await Large.Ours(db, s);
        var gate = new Gate(work, s.File, set, NullLogger<Gate>.Instance); Assert.True(await gate.Push(), gate.Why);
        async Task<int> Ask()
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            end.CancelAfter(TimeSpan.FromSeconds(30));
            for (; ; )
                try { return await work.In(async t => { await gate.Same(t); return 1; }, stop: end.Token); }
                catch (NpgsqlException) when (!end.IsCancellationRequested) { await Task.Delay(50, end.Token); }
        }
        Assert.Equal(1, await Ask()); await s.Backup(); Assert.Equal(1, await Ask()); await s.Restore(); Assert.Equal(Refusals.Shut, (await Assert.ThrowsAsync<Refuse>(Ask)).Refusal);
    }
    [Fact] public async Task OldCopyUnderARunningRequest() => await Task.WhenAll(Enumerable.Range(0, 3).Select(OldCopy));
    static async Task OldCopy(int turn)
    {
        // the copy takes the place of the database while both programs run: from the first request on nobody gets a "yes" from it
        await using var o = await Own.Make(new() { ["BeatSeconds"] = "600" }); var (c, s) = (o.C, o.Stack); var kim = await c.Enter(N("kim"));
        // the worst moment: the beat is the same, copy a has written the ban, copy b has not looked since (it looks each second, so three times at another moment)
        await s.Backup(); await Task.Delay(1200 + 330 * turn); Say.Yes(await c.Post<Yes>("/staff/ban", new BanAsk(Guid.NewGuid().ToString(), kim.Account, "cheating", null, "tester", null), null, "a"));
        await s.Restore(); for (var i = 0; i < 20; i++) Assert.NotNull((await new Client(s).Me(kim)).Refusal);
    }
    [Fact] public async Task JournalFolderAwayForAMoment()
    {
        await using var o = await Own.Make(); var (c, s) = (o.C, o.Stack); var p = await c.Enter(N("kim")); s.KillAll(); Directory.Move(s.Journal, s.Journal + "x"); await s.StartAll(); Say.Is(Refusals.Shut, await new Client(s).TryEnter(p)); Assert.Equal("open", await s.StateOf());
        Directory.Move(s.Journal + "x", s.Journal); await Later.Until(async () => (await new Client(s).TryEnter(p)).No == null);
    }
}
public sealed class RestoreQuiet : RestoreBase
{
    [Fact] public async Task QuietDay()
    {
        // nobody was banned since the copy: only the beat tells
        await using var o = await Own.Make(new() { ["BeatSeconds"] = "1" }); var p = await o.C.Enter(N("kim")); o.Stack.KillAll(); await o.Stack.Backup(); await o.Stack.StartAgain();
        Say.Yes(await o.C.As<Yes>(p, "/v1/logout")); await Task.Delay(3500); o.Stack.KillAll(); await o.Stack.Restore(); await o.Stack.StartAgain(); Assert.Equal("shut, old-copy", await o.Stack.StateOf());
        await OpenAgain(o, 0); Say.Is(Refusals.SessionOver, await o.C.Again(p.Refresh));
        // the journal itself is cut, and no act is in it: the count tells, also when it is opened by hand
        var f = o.Stack.File.Path; o.Stack.KillAll(); var some = File.ReadAllLines(f); await o.Stack.StartAgain(); await Task.Delay(3500); o.Stack.KillAll(); File.WriteAllText(f, string.Join("\n", some) + "\n");
        await o.Stack.StartAgain(); Assert.Equal("shut, journal-short", await o.Stack.StateOf()); o.Stack.KillAll(); var (code, said) = await o.Stack.Open(); Assert.True(code == 4 && said.Contains("journal-short"), said); await OpenAgain(o, 0, lost: true);
    }
    [Fact] public async Task ActsThatCommittedInTheOtherOrder()
    {
        // Lee's ban takes number 2 and is in the copy, Kim's takes number 1 and comes after it. The beat is the same, so only the acts can tell. Ann is made and banned after the copy
        await using var o = await Own.Make(new() { ["BeatSeconds"] = "600" }); var (c, s) = (o.C, o.Stack); var kim = await c.Enter(N("kim")); var lee = await c.Enter(N("lee")); const string next = "select setval(pg_get_serial_sequence('shell.journal', 'no'), ";
        await s.Sql(next + "2, false)"); Say.Yes(await c.Ban(lee.Account)); await Task.Delay(1500); s.KillAll(); await s.Backup(); await s.StartAgain();
        await s.Sql(next + "1, false)"); Say.Yes(await c.Ban(kim.Account)); await s.Sql(next + "3, false)"); await Task.Delay(2500); Assert.Equal("open", await s.StateOf());
        await s.Sql($"update shell.gate set beat = {await s.Ask<long>("select beat from shell.gate")}", "copy"); await s.Restore(); await Later.Until(async () => await s.StateOf() == "shut, old-copy", 8); await OpenAgain(o, 1); Say.Is(Refusals.Banned, await c.TryEnter(kim)); Say.Is(Refusals.Banned, await c.TryEnter(lee));
        s.KillAll(); await s.Backup();
        // a copy made between the file and the mark: the act is in the file, but not marked. Afterwards both sides must count the same
        await s.Sql("update shell.journal set written = false where no = 2; update shell.gate set written = written - 1", "copy"); await s.StartAgain(); var ann = await c.Enter(N("ann")); Say.Yes(await c.Ban(ann.Account)); s.KillAll(); await s.Restore(); await OpenAgain(o, 1);
        Say.Is(Refusals.Banned, await c.TryEnter(ann)); Say.Yes(await c.Unban(ann.Account)); Say.Yes(await c.TryEnter(ann));
        Assert.Equal((long)s.File.Read().Lines.Where(l => l.Act != null).Select(l => l.Act!.Id).Distinct().Count(), await s.Ask<long>("select written from shell.gate"));
    }
}
public sealed class RestoreJournal : RestoreBase
{
    [Fact] public async Task BothJournalsBeforeRestart()
    {
        var s = await Own.New(start: false, till: true);
        try
        {
            foreach (var file in new[] { s.File.Path, s.TillFile.Path })
            {
                var whole = File.ReadAllBytes(file); File.AppendAllText(file, "damaged\n");
                var lines = new List<string>();
                var (code, started) = await s.OpenAll(false, false, lines.Add);
                Assert.StartsWith(file == s.File.Path ? "door: journal-damaged" : "till: journal-damaged", lines.Last());
                Assert.Equal(4, code); Assert.Empty(started);
                foreach (var copy in Stack.Copies.Concat(Stack.Tills)) Assert.False(File.Exists(s.Log(copy)), copy);
                File.WriteAllBytes(file, whole);
            }
            var result = await s.OpenAll(false, false, Console.WriteLine);
            Assert.Equal(0, result.Code); Assert.Equal(Stack.Copies.Length + Stack.Tills.Length + 1, result.Started.Length);
            Assert.All(result.Started, line => { Assert.StartsWith("READY", line); Assert.EndsWith("open", line); });
        }
        finally { await Own.End(s); }
    }
    [Fact] public async Task JournalGoneOrShort()
    {
        await using var o = await Own.Make(); var (c, s) = (o.C, o.Stack); var p = await c.Enter(N("kim")); var q = await c.Enter(N("lee")); Say.Yes(await c.Ban(p.Account)); var whole = Copy(); Say.Yes(await c.Ban(q.Account)); var all = Copy();
        // cut while we run
        s.KillAll(); File.WriteAllBytes(s.File.Path, whole); await s.StartAgain(); Assert.Equal("shut, journal-short", await s.StateOf()); s.KillAll();
        var (code, said) = await s.Open(); Assert.Equal(4, code); Assert.Contains("journal-short", said); await OpenAgain(o, 0, lost: true);
        Assert.Equal(2, s.File.Read().Lines.Where(l => l.Act?.Kind == "ban").DistinctBy(l => l.Act!.Id).Count());                    // the database gave back what it knew
        // gone: nobody heals it silently
        s.KillAll(); File.Delete(s.File.Path); await s.StartAgain(); Assert.Equal("shut, journal-gone", await s.StateOf()); await Task.Delay(1500); Assert.False(s.File.There); s.KillAll();
        (code, said) = await s.Open(); Assert.Equal(4, code); Assert.Contains("journal-gone", said); await OpenAgain(o, 0, lost: true); Say.Is(Refusals.Banned, await c.TryEnter(p)); Assert.True(s.File.Read().Lines.Count(l => l.Act != null) >= 2);
        byte[] Copy() { using var f = new FileStream(s.File.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); var b = new byte[f.Length]; f.ReadExactly(b); return b; }
    }
    [Fact] public async Task NewDatabaseWithoutOpeningIsShut()
    {
        await using var o = await Own.Make(start: false); await o.Stack.Sql("update shell.gate set open = false, why = 'never-opened'"); Assert.Contains("never-opened", (await o.Stack.StartAll())[0]); Say.Is(Refusals.Shut, await o.C.TryEnter(new Person("x")));
    }
}

public sealed class Crash : RestoreBase
{
    [Fact] public async Task JournalAwayCannotWaitForever()
    {
        await using var o = await Own.Make(); var p = await o.C.Enter(N("kim")); var request = Guid.NewGuid();
        o.Stack.JournalAway(true);
        try
        {
            Say.Is(Refusals.JournalAway, await o.C.Ban(p.Account, request: request));
            using var run = new CrashRun(TimeSpan.FromSeconds(3));
            var c = new Client(o.Stack) { Stop = run.Stop };
            var error = await Assert.ThrowsAsync<TimeoutException>(() => run.Together(
                () => Task.CompletedTask, _ => run.Answer(() => c.Ban(p.Account, request: request))).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Contains(Refusals.JournalAway, error.Message);
        }
        finally { o.Stack.JournalAway(false); }
    }
    [Fact] public async Task DatabaseAway()
    {
        await using var o = await Own.Make(); var c = o.C; var p = await c.Enter(N("kim")); var city = await c.NewCity(p); Say.Yes(await city.Alive()); await Later.Until(async () => { var n = 0; foreach (var x in Stack.Copies) n += (await c.Cities(x)).Length; return n == 2; });
        await o.Stack.DatabaseAway(true); c = new Client(o.Stack);
        for (var i = 0; i < 4; i++) { var a = await c.Me(p); Say.Is(Refusals.TryAgain, a); Assert.NotNull(a.No!.RetryAfter); Say.Is(Refusals.TryAgain, await c.TryEnter(p)); Say.Is(Refusals.TryAgain, await c.Ban(p.Account)); }
        Assert.Single(await c.Cities()); Say.Yes(await c.Get<KeysAnswer>("/v1/keys")); Say.Yes(await c.Post<ChallengeAnswer>("/v1/challenge"));       // the list costs the database nothing (COMM-6)
        await o.Stack.DatabaseAway(false); Say.Yes(await c.Me(p)); Say.Yes(await c.TryEnter(p)); Say.Yes(await c.Ban(p.Account)); Assert.Equal("open", await o.Stack.StateOf());
    }
    [Fact] public async Task DatabaseHangs()
    {
        await using var o = await Own.Make(); var p = await o.C.Enter(N("kim")); var c = new Client(o.Stack); await using var x = new Npgsql.NpgsqlConnection(await o.Stack.AdminLine()); await x.OpenAsync(); await using (var t = await x.BeginTransactionAsync())
        {
            await using (var q = new Npgsql.NpgsqlCommand("lock table door.account", x, t)) await q.ExecuteNonQueryAsync();
            var w = System.Diagnostics.Stopwatch.StartNew(); var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => c.Me(p))); Assert.All(all, a => Say.Is(Refusals.TryAgain, a)); Assert.True(w.Elapsed.TotalSeconds < 12, "waited " + w.Elapsed);
        }
        Say.Yes(await o.C.Me(p));
    }
}

/// <summary>One deadline for the restarts and the requests that have to survive them.</summary>
sealed class CrashRun : IDisposable
{
    readonly CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    volatile string last = "no refusal yet";
    volatile string? broken;
    string Diagnosis => last + (broken == null ? "" : ", last connection error: " + broken);
    public CancellationToken Stop => end.Token;
    public CrashRun(TimeSpan limit) => end.CancelAfter(limit);
    public void Dispose() => end.Dispose();

    public async Task Together(Func<Task> restart, Func<Task, Task> work)
    {
        async Task Guard(Func<Task> act)
        {
            try { await act(); }
            catch { end.Cancel(); throw; }
        }
        var killer = Guard(restart);
        try { await Task.WhenAll(killer, Guard(() => work(killer))); }
        catch (Exception) when (killer.Exception?.InnerException is { } failure)
        { throw new InvalidOperationException($"Restart failed: {failure.Message}, last reply: {Diagnosis}", failure); }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        { throw new TimeoutException("Crash test timed out, last reply: " + Diagnosis); }
    }

    // Only a test killing the door itself expects broken connections and shut replies.
    public async Task<Said<T>> Answer<T>(Func<Task<Said<T>>> ask, Action? cut = null)
    {
        for (; ; )
        {
            Stop.ThrowIfCancellationRequested();
            try
            {
                var a = await ask();
                if (a.Refusal is not (Refusals.TryAgain or Refusals.JournalAway) && !(cut != null && a.Refusal == Refusals.Shut)) return a;
                last = $"{a.Refusal} (trace {a.Trace})";
            }
            catch (Exception e) when (cut != null && !Stop.IsCancellationRequested && e is HttpRequestException or TaskCanceledException)
            { cut(); broken = e.Message; await Task.Delay(20, Stop); continue; }
            await Task.Delay(100, Stop);
        }
    }
}

/// <summary>Kills the program in the middle, 100 times in all, while people log in, register, get passes, are banned and deleted. Then: is everything true that we said yes to?</summary>
public abstract class KillBase : RestoreBase
{
    sealed class Kim(Person p) { public Person P = p; public string? City, Number; public Guid Request = Guid.NewGuid(); public bool Banned, Gone; }

    protected static async Task Run(int kills, int seed)
    {
        await using var o = await Own.Make(new() { ["BeatSeconds"] = "1", ["Connections"] = "10" }); var s = o.Stack; var luck = new Random(seed);
        using var run = new CrashRun(TimeSpan.FromMinutes(5)); var c = new Client(s) { Stop = run.Stop, Patience = 12 };
        var town = await c.NewCity(await c.Enter(N("mayor"))); var people = new ConcurrentBag<Kim>(); var broken = 0; var acts = 0; var wrong = new ConcurrentQueue<string>();

        // asks until there is an answer. An answer that was lost may have counted or not: asking again must be harmless
        async Task<Said<T>> Sure<T>(Func<Task<Said<T>>> ask)
        {
            var a = await run.Answer(ask, () => Interlocked.Increment(ref broken));
            Interlocked.Increment(ref acts); return a;
        }
        void Want<T>(string? refusal, Said<T> a, string what) { if (a.Refusal != refusal) wrong.Enqueue($"{what}: wanted {refusal ?? "yes"}, got {a.Refusal ?? "yes"} (trace {a.Trace})"); }
        async Task Life(int n, Task killer, Client c)
        {
            var my = new Random(seed * 100 + n);
            while (!killer.IsCompleted)
            {
                var k = new Kim(new Person(N("kim"))); Want(null, await Sure(() => c.TryEnter(k.P)), "login"); var me = await Sure(() => c.Me(k.P)); Want(null, me, "me"); if (me.No != null) continue; k.P.Account = me.Ok.Account; people.Add(k);
                var r = await Sure(() => c.Register(k.P, "City", k.Request)); Want(null, r, "register"); k.City = r.Value?.Community;
                var pass = await Sure(() => c.Pass(k.P, town.Id)); Want(null, pass, "pass"); k.Number = pass.Value?.Person;
                var old = k.P.Refresh; var again = await Sure(() => c.Again(old)); Want(null, again, "refresh"); Client.Keep(k.P, again);        // a lost answer never locks him out (DOOR-4)
                var what = my.Next(3);
                if (what == 0) { var request = Guid.NewGuid(); Want(null, await Sure(() => c.Ban(k.P.Account, null, request)), "ban"); k.Banned = true; }
                if (what == 1) { Want(null, await Sure(() => c.As<Yes>(k.P, "/v1/communities/close", new CommunityAsk(k.City!))), "close"); Want(null, await Sure(() => c.Delete(k.P)), "delete"); k.Gone = true; }
            }
        }
        async Task Restart()
        {
            for (var i = 0; i < kills; i++)
            {
                await Task.Delay(luck.Next(20, 500), run.Stop); var which = luck.Next(4) switch { 0 => Stack.Copies, 1 => ["a"], _ => new[] { "b" } };
                Parallel.ForEach(which, s.Kill);
                await Task.WhenAll(which.Select(async copy =>
                {
                    var line = await s.Start(copy, run.Stop, seconds: 60);
                    Assert.True(line.StartsWith("READY") && line.EndsWith("open"), $"{copy} restart: {line}");
                }));
            }
        }
        var during = new Client(s) { Stop = run.Stop };
        await run.Together(Restart, killer => Task.WhenAll(Enumerable.Range(0, 5).Select(n => Life(n, killer, during))));
        Assert.Empty(wrong); Assert.True(broken >= kills / 3, $"only {broken} requests were cut");

        // everything we said yes to
        var news = new List<Order>(); for (var after = 0L; ;) { var n = await town.Read(after.ToString()); news.AddRange(n.Orders); if (n.Next == after) break; after = n.Next; }
        Assert.Equal(Enumerable.Range(1, news.Count).Select(i => (long)i), news.Select(n => n.N));
        await Parallel.ForEachAsync(people, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (k, _) =>
        {
            if (k.Banned) { Say.Is(Refusals.Banned, await c.Me(k.P)); Say.Is(Refusals.Banned, await c.TryEnter(k.P)); Assert.Single(news, n => n.Who == k.Number && n.Kind == NewsKinds.Banned); }
            else if (k.Gone) { Say.Is(Refusals.SessionOver, await c.Me(k.P)); Assert.Single(news, n => n.Who == k.Number && n.Kind == NewsKinds.Gone); Assert.NotEqual(k.P.Account, (await c.Enter(k.P.Login)).Account); }
            else { Say.Yes(await c.Me(k.P)); Assert.Equal(k.Number, (await c.Pass(k.P, town.Id)).Ok.Person); Assert.Equal(k.City, (await c.Register(k.P, "City", k.Request)).Ok.Community); }
        });
        Assert.Equal(0, await s.Ask<long>("select count(*) from (select owner from communities.community where owner is not null group by owner having count(*) > 1) x"));
        // no half act: a ban has its journal row, its case and its dead session together; the file has every row once or more, and nothing else
        Assert.Equal(await s.Ask<long>("select count(*) from shell.journal where kind = 'ban'"), await s.Ask<long>("select count(*) from bans.ban_case"));
        Assert.Equal(0, await s.Ask<long>("select count(*) from bans.ban_case b join door.account a on a.\"Id\" = b.account where a.\"ShutCase\" is distinct from b.id"));
        Assert.Equal(0, await s.Ask<long>("select count(*) from shell.journal where not written"));
        Assert.Equal((await s.Rows("select id from shell.journal")).Select(r => (Guid)r["id"]!).Order(), s.File.Read().Lines.Where(l => l.Act != null).Select(l => l.Act!.Id).Distinct().Order());
        TestContext.Current.TestOutputHelper!.WriteLine($"KILLS {kills}: {people.Count} people, {acts} answered acts, {broken} requests cut in the middle, {people.Count(k => k.Banned)} bans, {people.Count(k => k.Gone)} deletions, all true afterwards");
    }
}
// four at the same time, 100 together
public sealed class Kill1 : KillBase { [Fact] public Task Kill100_first25() => Run(25, 1); }
public sealed class Kill2 : KillBase { [Fact] public Task Kill100_second25() => Run(25, 2); }
public sealed class Kill3 : KillBase { [Fact] public Task Kill100_third25() => Run(25, 3); }
public sealed class Kill4 : KillBase { [Fact] public Task Kill100_fourth25() => Run(25, 4); }
