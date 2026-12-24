using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Online.Shell;

public sealed record Entry(long No, Guid Id, DateTimeOffset At, string Kind, JsonElement Body);
/// <summary>One line of the file is one of three: an act, a beat (both sides counted on), or a new life after a restore.</summary>
public sealed record Line(Entry? Act = null, long? Beat = null, long? Life = null);

/// <summary>The journal: a file at another place that only grows (SHELL-2, 3, 6).</summary>
public sealed class JournalFile(string folder)
{
    public static readonly JsonSerializerOptions Form = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public string Path { get; } = System.IO.Path.Combine(folder, "journal.txt");
    public bool There => File.Exists(Path);

    static string Sum(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];
    static string Write(Line l) { var s = JsonSerializer.Serialize(l, Form); return Sum(s) + " " + s + "\n"; }

    /// <summary>Only by hand, once: a missing file never heals itself (SHELL-4).</summary>
    public void Create()
    {
        Directory.CreateDirectory(folder);
        using var f = new FileStream(Path, FileMode.CreateNew, FileAccess.Write);
        f.Write(Encoding.UTF8.GetBytes(Write(new Line(Beat: 0)))); f.Flush(true);
    }

    public void Append(IEnumerable<Line> lines)
    {
        using var a = Work.Trace.StartActivity("journal to disk");
        using var f = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var text = new StringBuilder();
        if (f.Length > 0) { f.Seek(-1, SeekOrigin.End); if (f.ReadByte() != '\n') text.Append('\n'); }   // a torn line of a killed program stays alone
        foreach (var l in lines) text.Append(Write(l));
        f.Seek(0, SeekOrigin.End); f.Write(Encoding.UTF8.GetBytes(text.ToString())); f.Flush(true);
    }

    /// <summary>All whole lines from <paramref name="from"/> on; torn ones are skipped. Returns where the next reading starts.</summary>
    public (List<Line> Lines, long Next) Read(long from = 0)
    {
        using var f = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (f.Length < from) return ([], -1);                       // shorter than before: somebody cut it
        f.Seek(from, SeekOrigin.Begin);
        var b = new byte[f.Length - from]; f.ReadExactly(b);
        var end = Array.LastIndexOf(b, (byte)'\n') + 1;
        var r = new List<Line>();
        foreach (var s in Encoding.UTF8.GetString(b, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (s.Length > 17 && s[..16] == Sum(s[17..])) r.Add(JsonSerializer.Deserialize<Line>(s[17..], Form)!);
        return (r, from + end);
    }
}

/// <summary>Is the backend open, and do database and journal fit? (SHELL-4, 5, 13). Runs in every copy, each second.</summary>
public sealed class Gate(Work work, JournalFile file, Settings s, ILogger<Gate> log) : BackgroundService
{
    public const long Lock = 7_101;                                // one writer of the file at a time, over all copies
    sealed record Row(long Life, bool Open, long Beat, long Written, string? Why);
    readonly HashSet<Guid> inFile = [];
    readonly SemaphoreSlim one = new(1);
    long read, beat = -1, lives, life, nextBeat;
    volatile bool open;
    public bool Open => open;
    public string Why { get; private set; } = "starting";
    public long Life => Interlocked.Read(ref life);

    /// <summary>Writes what is waiting. True = we are open and everything committed before this call is in the file.</summary>
    public async Task<bool> Push()
    {
        await one.WaitAsync();
        try { await Look(); return open; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NpgsqlException or TimeoutException) { log.LogWarning("journal: {Why}", e.Message); return false; }
        finally { one.Release(); }
    }

    async Task Look()
    {
        await using var c = await work.Db.OpenConnectionAsync();
        // held over the commit, until the beat is in the file too; if we die, the database lets go of it
        await c.ExecuteAsync("select pg_advisory_lock(@Lock)", new { Lock });
        try { await Look(c); } finally { if (c.State == System.Data.ConnectionState.Open) await c.ExecuteAsync("select pg_advisory_unlock(@Lock)", new { Lock }); }
    }
    async Task Look(NpgsqlConnection c)
    {
        long? told = null;
        await using (var t = await c.BeginTransactionAsync())
        {
            var row = await c.QuerySingleAsync<Row>("select life, open, beat, written, why from shell.gate", transaction: t);
            var why = await Misfit(c, t, row);
            if (why != null && row.Open) { await c.ExecuteAsync("update shell.gate set open = false, why = @why", new { why }, t); await t.CommitAsync(); Shut(why); return; }
            if (!row.Open) { Shut(row.Why ?? "shut"); return; }
            Interlocked.Exchange(ref life, row.Life);
            var due = (await c.QueryAsync<(long No, Guid Id, DateTime At, string Kind, string Body)>(
                "select no, id, at, kind, body::text from shell.journal where not written order by no", transaction: t)).AsList();
            if (due.Count > 0)
            {
                file.Append(due.Select(d => new Line(new Entry(d.No, d.Id, d.At, d.Kind, JsonDocument.Parse(d.Body).RootElement))));
                await c.ExecuteAsync("update shell.journal set written = true where id = any(@ids)", new { ids = due.Select(d => d.Id).ToArray() }, t);
                await c.ExecuteAsync("update shell.gate set written = written + @Count", new { due.Count }, t);
            }
            if (Environment.TickCount64 >= nextBeat)
            {
                nextBeat = Environment.TickCount64 + s.BeatSeconds * 1000L;
                told = beat + 1; await c.ExecuteAsync("update shell.gate set beat = @told", new { told }, t);
            }
            await t.CommitAsync();
            // the database first, then the file: the file never knows more than the database, unless that is an old copy
            if (told != null) file.Append([new Line(Beat: told)]);
            if (!open) { open = true; Why = "open"; log.LogInformation("open, life {Life}", row.Life); }
        }
    }
    void Shut(string why) { if (open || Why != why) log.LogError("SHUT: {Why}", why); open = false; Why = why; }

    /// <summary>Two marks tell in one row whether we are an old copy: the beat, and how many acts the database has seen written. Only when they
    /// differ from the file are the acts compared one by one. The highest number would not do: two acts can commit in the other order.</summary>
    async Task<string?> Misfit(NpgsqlConnection c, NpgsqlTransaction t, Row row)
    {
        if (!file.There) return "journal-gone";
        var (lines, next) = file.Read(read);
        if (next < 0) return "journal-cut";
        var first = read == 0; read = next;
        inFile.UnionWith(lines.Where(l => l.Act != null).Select(l => l.Act!.Id));
        lives = Math.Max(lives, lines.Max(l => l.Life) ?? 0); beat = Math.Max(beat, lines.Max(l => l.Beat) ?? 0);
        if (lives > row.Life || beat > row.Beat) return "old-copy";
        if (row.Beat > beat + 1) return "journal-short";
        if (!first && row.Written == inFile.Count) return null;
        if (await c.ExecuteScalarAsync<int>("select count(*)::int from shell.journal where id = any(@all)", new { all = inFile.ToArray() }, t) < inFile.Count) return "old-copy";
        return (await c.QueryAsync<Guid>("select id from shell.journal where written", transaction: t)).All(inFile.Contains) ? null : "journal-short";
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested) { await Push(); try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { return; } }
    }
}
