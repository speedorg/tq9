using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Online.Shell;

public sealed record Entry(long No, Guid Id, DateTimeOffset At, string Kind, JsonElement Body);
/// <summary>One line of the file is one of three: an act, a beat (both sides counted on), or a new life after a restore.</summary>
/// <param name="Bad">With a new life: so many damaged lines the person who opened had seen.</param>
/// <param name="Lost">With a new life: acts were lost before it. A copy older than this life misses them too, however often it is put back.</param>
public sealed record Line(Entry? Act = null, long? Beat = null, long? Life = null, int? Bad = null, bool? Lost = null);

/// <summary>The journal: a file at another place that only grows (SHELL-2, 3, 6).</summary>
public sealed class JournalFile(IPlace place)
{
    public JournalFile(string folder) : this(new FolderPlace(folder)) { }
    /// <summary>A folder, or the address of a keeper on another machine.</summary>
    public static JournalFile At(Settings set) => new(set.Journal.StartsWith("http") ? new KeeperPlace(set.Journal, KeyFile.Read(set.Keys, "keeper.key")[0]) : new FolderPlace(set.Journal));
    public static readonly JsonSerializerOptions Form = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public string Path => place is FolderPlace f ? f.Path : "";
    public bool There => place.There;
    public bool Gone => place.Gone;

    static string Sum(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];
    static string Write(Line l) { var s = JsonSerializer.Serialize(l, Form); return Sum(s) + " " + s + "\n"; }
    /// <summary>Null = nobody can read it: torn, changed, or no line of ours in spite of a right sum.</summary>
    static Line? Of(string s)
    {
        if (s.Length <= 17 || s[16] != ' ' || s[..16] != Sum(s[17..])) return null;
        try { return JsonSerializer.Deserialize<Line>(s[17..], Form) is { } l && (l.Beat ?? l.Life ?? l.Act?.No) != null && l.Act is null or { Kind: not null, Body.ValueKind: JsonValueKind.Object } ? l : null; } catch (JsonException) { return null; }
    }
    public static bool Whole(string s) => Of(s) != null;

    /// <summary>Only by hand, once: a missing file never heals itself (SHELL-4).</summary>
    public void Create() => place.Create(Encoding.UTF8.GetBytes(Write(new Line(Beat: 0))));

    /// <summary>Returns where the file ends now.</summary>
    public long Append(IEnumerable<Line> lines)
    {
        using var a = Work.Trace.StartActivity("journal to disk"); return place.Append(Encoding.UTF8.GetBytes(string.Concat(lines.Select(Write))));
    }

    /// <summary>All whole lines from <paramref name="from"/> on; torn ones are skipped. Returns where the next reading starts.</summary>
    public (List<Line> Lines, long Next) Read(long from = 0)
    {
        if (place.Read(from) is not { } b) return ([], -1);                       // shorter than before: somebody cut it
        var end = Array.LastIndexOf(b, (byte)'\n') + 1;
        return (Encoding.UTF8.GetString(b, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Of).OfType<Line>().ToList(), from + end);
    }
    /// <summary>Lines nobody can read any more, in which an act may have stood. Not a torn one that stands whole further down or is still the last,
    /// not a beat. What a person had seen when he opened is told apart: nobody asks him twice.</summary>
    public (int All, int New) Damaged()
    {
        var lines = Encoding.UTF8.GetString(place.Read(0)!).Split('\n')[..^1].Where(s => s != "").Select(s => (Text: s, Whole: Whole(s))).ToList();
        var good = lines.Where(l => l.Whole).Select(l => l.Text).ToList();
        var all = lines.Count(l => !l.Whole && !(l.Text.Length > 17 && l.Text[17..].StartsWith("{\"beat\"")) && !good.Any(g => g.StartsWith(l.Text, StringComparison.Ordinal)));
        return (all, all - (Read().Lines.LastOrDefault(l => l.Life != null)?.Bad ?? 0));
    }
}

/// <summary>Is the backend open, and do database and journal fit? (SHELL-4, 5, 13). Runs in every copy, each second.</summary>
public sealed class Gate(Work work, JournalFile file, Settings s, ILogger<Gate> log) : BackgroundService
{
    sealed record Row(long Life, bool Open, long Beat, long Written, string? Why, string Home);
    /// <summary>Which database this is: one that was put back has another number, or its PostgreSQL was started anew.</summary>
    const string Here = "(select oid::text from pg_database where datname = current_database()) || ' ' || extract(epoch from pg_postmaster_start_time())::text";
    readonly HashSet<Guid> inFile = [];
    readonly SemaphoreSlim one = new(1);
    long read, beat = -1, lives, life, nextBeat, seenBeat, seenWritten;
    bool compared;
    volatile string home = "";
    volatile bool open;
    public bool Open => open;
    public string Why { get; private set; } = "starting";
    public long Life => Interlocked.Read(ref life);

    /// <summary>Writes what is waiting. True = we are open and everything committed before this call is in the file.</summary>
    /// <param name="mine">The act that waits: if an old copy took the database's place meanwhile, it is in no file.</param>
    public async Task<bool> Push(Guid? mine = null)
    {
        await one.WaitAsync();
        try { await Look(); return open && (mine is not { } m || inFile.Contains(m)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NpgsqlException or TimeoutException) { log.LogWarning("journal: {Why}", e.Message); return false; }
        finally { one.Release(); }
    }

    /// <summary>Asked inside the transaction of every request: is this still the database we looked at? (SHELL-4)</summary>
    public async Task Same(Tx t)
    {
        if (!await t.One<bool>($"select exists (select from {s.Books}.gate where open and life = @life and beat >= @beat and written >= @written and " + Here + " = @home)",
            new { home, life = Life, beat = Interlocked.Read(ref seenBeat), written = Interlocked.Read(ref seenWritten) })) throw new Refuse(Online.Contract.Refusals.Shut, 503) { RetryAfter = 10 };
    }

    async Task Look()
    {
        await using var c = await work.Db.OpenConnectionAsync();
        // held over the commit, until the beat is in the file too; if we die, the database lets go of it
        await c.ExecuteAsync($"select pg_advisory_lock({s.GateLock})");
        try { await Look(c); } finally { if (c.State == System.Data.ConnectionState.Open) await c.ExecuteAsync($"select pg_advisory_unlock({s.GateLock})"); }
    }
    async Task Look(NpgsqlConnection c)
    {
        long? told = null;
        await using (var t = await c.BeginTransactionAsync())
        {
            var row = await c.QuerySingleAsync<Row>("select life, open, beat, written, why, " + Here + $" as home from {s.Books}.gate", transaction: t);
            if (home != row.Home) { compared = false; }
            var why = await Misfit(c, t, row);
            if (why != null && row.Open) { await c.ExecuteAsync($"update {s.Books}.gate set open = false, why = @why", new { why }, t); await t.CommitAsync(); Shut(why); return; }
            if (!row.Open) { Shut(row.Why ?? "shut"); return; }
            home = row.Home; Interlocked.Exchange(ref life, row.Life);
            var due = (await c.QueryAsync<(long No, Guid Id, DateTime At, string Kind, string Body)>(
                $"select no, id, at, kind, body::text from {s.Books}.journal where not written order by no", transaction: t)).AsList();
            if (due.Count > 0)
            {
                read = file.Append(due.Select(d => new Line(new Entry(d.No, d.Id, d.At, d.Kind, JsonDocument.Parse(d.Body).RootElement))));      // from here on a shorter file is a cut one
                inFile.UnionWith(due.Select(d => d.Id));
                await c.ExecuteAsync($"update {s.Books}.journal set written = true where id = any(@ids)", new { ids = due.Select(d => d.Id).ToArray() }, t);
                await c.ExecuteAsync($"update {s.Books}.gate set written = written + @Count", new { due.Count }, t);
            }
            if (Environment.TickCount64 >= nextBeat)
            {
                nextBeat = Environment.TickCount64 + s.BeatSeconds * 1000L;
                told = beat + 1; await c.ExecuteAsync($"update {s.Books}.gate set beat = @told", new { told }, t);
            }
            await t.CommitAsync();
            Interlocked.Exchange(ref seenBeat, told ?? row.Beat); Interlocked.Exchange(ref seenWritten, row.Written + due.Count);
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
        if (file.Gone) return "journal-gone";
        var (lines, next) = file.Read(read);
        if (next < 0) return "journal-cut";
        read = next;
        inFile.UnionWith(lines.Where(l => l.Act != null).Select(l => l.Act!.Id));
        lives = Math.Max(lives, lines.Max(l => l.Life) ?? 0); beat = Math.Max(beat, lines.Max(l => l.Beat) ?? 0);
        if (!compared && file.Damaged().New > 0) return "journal-damaged";
        if (lives > row.Life || beat > row.Beat) return "old-copy";
        if (row.Beat > beat + 1 || row.Life > lives) return "journal-short";
        if (compared && row.Written == inFile.Count) return null;
        if (await c.ExecuteScalarAsync<int>($"select count(*)::int from {s.Books}.journal where id = any(@all)", new { all = inFile.ToArray() }, t) < inFile.Count) return "old-copy";
        if (!(await c.QueryAsync<Guid>($"select id from {s.Books}.journal where written", transaction: t)).All(inFile.Contains)) return "journal-short";
        compared = true; return null;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested) { await Push(); try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { return; } }
    }
}
