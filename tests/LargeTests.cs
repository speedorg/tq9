using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;

namespace Online.Tests;

/// <summary>The journal of years: read in pieces, wherever they end, and opened again after a restore. ONLINE_ACTS=1000000 measures a large one.</summary>
public sealed class Large
{
    /// <summary>A place that gives as little as it likes, as a slow line does.</summary>
    sealed class Crumbs(byte[] all, Random dice) : IPlace
    {
        public bool There => true; public bool Gone => false; public long Length => all.Length; public void Create(byte[] first) => throw new NotSupportedException(); public long Append(byte[] lines) => throw new NotSupportedException();
        public byte[]? Read(long from, int most) => from > all.Length ? null : all[(int)from..(int)Math.Min(all.Length, from + Math.Min(most, dice.Next(1, 90)))];
    }
    [Fact] public void PiecesEndAnywhere()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "pieces-" + Guid.NewGuid().ToString("N"));
        try
        {
            var f = new JournalFile(folder); f.Create(); Line Act(int i) => new(new Entry(i, Guid.NewGuid(), DateTimeOffset.UnixEpoch, "ban", JsonSerializer.SerializeToElement(new { reason = "Größe 🙂 " + new string('x', i * 7 % 400) })));
            f.Append(Enumerable.Range(1, 60).Select(Act)); var whole = File.ReadAllBytes(f.Path); var torn = whole[..^25]; var again = Encoding.UTF8.GetString(whole).Split('\n')[^2];
            // the last line torn, a strange one, then the torn one whole again, and one that is being written
            byte[] all = [.. torn, .. "\nsomething else\n"u8, .. Encoding.UTF8.GetBytes(again + "\n"), .. Encoding.UTF8.GetBytes(again)[..70]];
            for (var seed = 0; seed < 40; seed++)
            {
                var j = new JournalFile(new Crumbs(all, new Random(seed))); var (lines, next) = j.Read(); Assert.Equal(60, lines.Count(l => l.Act != null)); Assert.Equal(all.Length - 70, next); Assert.Equal((1, 1), j.Damaged());
                Assert.Equal(-1, j.Read(all.Length + 1).Next); Assert.Equal((0, (long)all.Length - 70), (j.Read(next).Lines.Count, j.Read(next).Next));
            }
        }
        finally { Directory.Delete(folder, true); }
    }
    /// <summary>The real file in small pieces; the third, sixth and ninth reading fail, or the file is cut after the first piece.</summary>
    sealed class Bad(string folder, bool cut) : IPlace
    {
        readonly FolderPlace real = new(folder); int asked; public long Length => real.Length;
        public bool There => real.There; public bool Gone => real.Gone; public void Create(byte[] first) => real.Create(first); public long Append(byte[] lines) => real.Append(lines);
        public byte[]? Read(long from, int most) => ++asked > 1 && cut ? null : asked is 3 or 6 or 9 ? throw new IOException("the line broke") : real.Read(from, Math.Min(most, 700));
    }
    sealed class Nothing : IReplay { public string Acts => "acts"; public Task NewLife(Tx t, long life, bool lost) => Task.CompletedTask; public Task Again(Tx t, Entry act) => Task.CompletedTask; public Task<string> Done(Tx t, bool lost) => Task.FromResult(""); }
    /// <summary>What a program holds, without the program: it looks only when we say so.</summary>
    internal static async Task<(Work, Settings)> Ours(NpgsqlDataSource db, Stack s) { var set = new Settings { Database = await s.AdminLine(), Keys = s.Keys }; return (new Work(db, TimeProvider.System, new Chance(), set), set); }
    [Fact] public async Task ReadingFailsInTheMiddle()
    {
        await using var o = await Own.Make(); var s = o.Stack; foreach (var n in new[] { "kim", "lee", "sam" }) Say.Yes(await o.C.Ban((await o.C.Enter(n)).Account)); await s.Backup(); s.KillAll();
        // a damaged line that a person has seen: counted twice it would look like new damage and shut us for good
        await File.AppendAllTextAsync(s.File.Path, "abc\n"); var (code, said) = await s.Open(journalIsLost: true); Assert.True(code == 0, said);
        for (var i = 0; i < 9; i++) s.File.Append([new Line(Beat: 0)]);
        await using var db = NpgsqlDataSource.Create(await s.AdminLine()); var (work, set) = await Ours(db, s);
        var gate = new Gate(work, new JournalFile(new Bad(s.Journal, false)), set, NullLogger<Gate>.Instance); var tries = 0; while (!await gate.Push()) Assert.True(++tries < 30, gate.Why);
        Assert.True(tries > 1); Assert.Equal("open", await s.StateOf());
        // cut while it is opened by hand: the beginning alone is not the journal
        var life = await s.Ask<long>("select life from shell.gate"); said = await new Opening(work, new JournalFile(new Bad(s.Journal, true)), set, new Nothing()).Open(false); Assert.StartsWith("journal-cut", said); Assert.Equal(life, await s.Ask<long>("select life from shell.gate"));
    }
    [Fact] public async Task DamageUnderANewDatabase()
    {
        // the program runs, has read the file and remembers it; then a line of it goes bad and the database is put back as it was: only the file can tell
        await using var o = await Own.Make(new() { ["BeatSeconds"] = "600" }); var s = o.Stack; var p = await o.C.Enter("kim"); Say.Yes(await o.C.Ban(p.Account)); await Task.Delay(1500); await s.Backup();
        var path = s.File.Path; byte[] all; await using (var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) { all = new byte[f.Length]; await f.ReadExactlyAsync(all); f.Seek(all.AsSpan().IndexOf("cheating"u8), SeekOrigin.Begin); f.WriteByte((byte)'C'); }
        await s.Restore(); await Later.Until(async () => await s.StateOf() == "shut, journal-damaged");
        // a person has seen it and opens: the programs that still run must not shut again because of what they remember
        var (code, said) = await s.Open(journalIsLost: true); Assert.True(code == 0, said); await Task.Delay(3000); Assert.Equal("open", await s.StateOf()); Say.Yes(await o.C.Ban((await o.C.Enter("lee")).Account));
    }
    [Fact] public async Task OpenedBehindATornLine()
    {
        // killed while it wrote, then put back and opened: the line of the new life ends the torn one, and that is no new damage
        await using var o = await Own.Make(); var s = o.Stack; Say.Yes(await o.C.Ban((await o.C.Enter("kim")).Account)); await s.Backup(); s.KillAll(); var other = new Line(new Entry(99, Guid.NewGuid(), DateTimeOffset.UnixEpoch, "ban", JsonSerializer.SerializeToElement(new { a = 1 })));
        var f = s.File; f.Append([other]); var all = await File.ReadAllBytesAsync(f.Path); await File.WriteAllBytesAsync(f.Path, all[..^30]); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0 && said.Contains("cut off in the middle"), said);
        foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); Assert.Equal("open", await s.StateOf()); Assert.Equal((1, 0), f.Damaged());
        // only the end of the last line is missing: its act counts
        s.KillAll(); var more = new Line(other.Act! with { Id = Guid.NewGuid(), No = 100, Kind = "free", Body = JsonSerializer.SerializeToElement(new { account = Guid.NewGuid(), by = "tester" }) }); f.Append([more]); all = await File.ReadAllBytesAsync(f.Path); await File.WriteAllBytesAsync(f.Path, all[..^1]);
        (code, said) = await s.Open(); Assert.True(code == 0 && said.Contains(" 1 acts replayed") && !said.Contains("cut off"), said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); Assert.Equal("open", await s.StateOf()); s.KillAll();
        // and if it is written whole later on, it does not make room for another bad line
        f.Append([other]); await File.AppendAllTextAsync(f.Path, "abc\n"); Assert.Equal((1, 1), f.Damaged());
    }
    [Fact] public async Task BothPutBack()
    {
        // database and journal together put back to yesterday: they fit, and only a program that still runs knows that the journal was longer
        await using var o = await Own.Make(); var s = o.Stack; Say.Yes(await o.C.Ban((await o.C.Enter("kim")).Account)); s.KillAll(); await s.Backup(); var old = await File.ReadAllBytesAsync(s.File.Path);
        await s.StartAll(); Say.Yes(await o.C.Ban((await o.C.Enter("lee")).Account)); s.KillAll();
        await using var db = NpgsqlDataSource.Create(await s.AdminLine()); var (work, set) = await Ours(db, s); var gate = new Gate(work, s.File, set, NullLogger<Gate>.Instance); Assert.True(await gate.Push(), gate.Why);
        await s.Restore(); await File.WriteAllBytesAsync(s.File.Path, old); s.File.Append(Enumerable.Repeat(new Line(Beat: 0), 60));        // and it has grown since, so its length tells nothing
        for (var i = 0; i < 5; i++) Assert.False(await gate.Push()); Assert.Equal("shut, journal-cut", await s.StateOf());
    }
    [Fact] public async Task BothPutBackBetweenTwoActs()
    {
        // no act since, only beats: but somebody may have logged out, and that stands in no journal
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll(); await using var db = NpgsqlDataSource.Create(await s.AdminLine()); var (work, set) = await Ours(db, s); set.BeatSeconds = 0;
        var gate = new Gate(work, s.File, set, NullLogger<Gate>.Instance); Assert.True(await gate.Push(), gate.Why); await s.Backup(); var old = await File.ReadAllBytesAsync(s.File.Path); await Later.Until(() => gate.Push()); for (var i = 0; i < 3; i++) Assert.True(await gate.Push(), gate.Why);
        await s.Restore(); await File.WriteAllBytesAsync(s.File.Path, old); for (var i = 0; i < 5; i++) Assert.False(await gate.Push()); Assert.Equal("shut, journal-cut", await s.StateOf());
    }
    /// <summary>The real file; counts how often it is looked at.</summary>
    sealed class Counted(string folder) : IPlace
    {
        readonly FolderPlace real = new(folder); public int Looks; public bool There => real.There; public bool Gone { get { Interlocked.Increment(ref Looks); return real.Gone; } }
        public long Length => real.Length; public void Create(byte[] first) => real.Create(first); public readonly ManualResetEventSlim Go = new(true); public long Append(byte[] lines) { Assert.True(Go.Wait(20_000)); return real.Append(lines); } public byte[]? Read(long from, int most) => real.Read(from, most);
    }
    [Fact] public async Task OneWritesForAllWhoWait()
    {
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll(); await using var db = NpgsqlDataSource.Create(await s.AdminLine()); var (work, set) = await Ours(db, s);
        var place = new Counted(s.Journal); var gate = new Gate(work, new JournalFile(place), set, NullLogger<Gate>.Instance); Assert.True(await gate.Push(), gate.Why); place.Looks = 0;
        async Task<Guid> Act() { var id = Guid.NewGuid(); await s.Sql($"insert into shell.journal (id, at, kind, body) values ('{id}', now(), 'ban', '{{}}')"); return id; }
        bool Stands(Guid id) => s.File.Read().Lines.Any(l => l.Act?.Id == id);
        // the first one hangs at the disk while 59 others act and come; half of them do not say which act it was
        place.Go.Reset(); var first = await Act(); var one = Task.Run(() => gate.Push(first)); await Later.Until(() => Task.FromResult(place.Looks > 0)); await Task.Delay(100);
        var ids = new List<Guid>(); for (var i = 0; i < 59; i++) ids.Add(await Act()); var all = ids.Select(async (id, i) => { Assert.True(await gate.Push(i % 2 == 0 ? id : null)); Assert.True(Stands(id)); }).ToList();
        place.Go.Set(); Assert.True(await one); await Task.WhenAll(all); Assert.Equal(2, place.Looks); var last = await Act(); Assert.True(await gate.Push()); Assert.True(Stands(last));
    }
    [Fact] public async Task ThousandsWait()
    {
        // after a lost journal every act waits for the new file
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll(); File.Delete(s.File.Path);
        await s.Sql("insert into shell.journal (id, at, kind, written, body) select gen_random_uuid(), now(), 'ban', true, '{}' from generate_series(1, 5000)"); var (code, said) = await s.Open(journalIsLost: true); Assert.True(code == 0, said);
        foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); Say.Yes(await o.C.Ban((await o.C.Enter("kim")).Account)); Assert.Equal(await s.Ask<long>("select count(*) from shell.journal"), s.File.Read().Lines.Where(l => l.Act != null).Select(l => l.Act!.Id).Distinct().Count()); Assert.Equal("open", await s.StateOf());
    }
    [Fact] public async Task OpenedAfterARestore()
    {
        var many = int.Parse(Environment.GetEnvironmentVariable("ONLINE_ACTS") ?? "3000"); var late = many / 50;
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll();
        async Task Add(int n)
        {
            for (; n > 0; n -= 20_000)
            {
                var part = Math.Min(n, 20_000); var from = await s.Ask<long>("select coalesce(max(no), 0) from shell.journal");
                await s.Sql($"""
                    insert into shell.journal (id, at, kind, written, body) select id, now(), 'ban', true, jsonb_build_object('case', id, 'account', gen_random_uuid(), 'reason', 'cheating', 'by', 'load', 'until', now() + interval '9 days', 'made', now(),
                        'hashes', jsonb_build_array(encode(sha256(id::text::bytea), 'base64'))) from (select gen_random_uuid() as id from generate_series(1, {part})) i
                    """);
                s.File.Append((await s.Rows($"select no, id, body::text as body from shell.journal where no > {from} order by no")).Select(r => new Line(new Entry((long)r["no"]!, (Guid)r["id"]!, DateTimeOffset.UtcNow, "ban", JsonDocument.Parse((string)r["body"]!).RootElement))));
            }
        }
        await Add(many - late); await s.Sql("update shell.gate set written = (select count(*) from shell.journal)"); await s.Backup(); await Add(late); await s.Restore();
        var clock = Stopwatch.StartNew(); var (code, said) = await s.Open(); var open = clock.Elapsed; Assert.True(code == 0, said); Assert.Contains($"{late} acts replayed", said);
        clock.Restart(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); var start = clock.Elapsed;
        clock.Restart(); Say.Yes(await o.C.Get<string>("/v1/servers")); Assert.Equal(late, await s.Ask<long>("select count(*) from bans.ban_case where by_whom = 'load'"));
        Console.WriteLine($"LARGE JOURNAL: {many} acts, {new FileInfo(s.File.Path).Length / 1_000_000} MB, {late} replayed; opened in {open.TotalSeconds:0.0} s, both copies up in {start.TotalSeconds:0.0} s");
    }
}
