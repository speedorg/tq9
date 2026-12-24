using System.Diagnostics;
using System.Text;
using System.Text.Json;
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
        public bool There => true; public bool Gone => false; public void Create(byte[] first) => throw new NotSupportedException(); public long Append(byte[] lines) => throw new NotSupportedException();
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
