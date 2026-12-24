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

    /// <summary>Every line from there on, in pieces: the journal of a few years is larger than one text can be. A line that nobody can read is a null. Returns where the next reading starts, -1 = the file is shorter than that: somebody cut it.</summary>
    /// <param name="till">Told after each piece: if the next one fails, go on from there, else a line would be seen twice.</param>
    public long Each(long from, Action<Line?, string> see, Action<long>? till = null)
    {
        var rest = Array.Empty<byte>();
        while (place.Read(from + rest.Length, 4 << 20) is { } b)
        {
            if (b.Length == 0) return from;
            byte[] all = [.. rest, .. b]; var end = Array.LastIndexOf(all, (byte)'\n') + 1; rest = all[end..]; from += end;
            foreach (var s in Encoding.UTF8.GetString(all, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries)) see(Of(s), s);
            till?.Invoke(from);
        }
        return -1;
    }
    /// <summary>All whole lines from <paramref name="from"/> on, at once: for a piece that is known to be small.</summary>
    public (List<Line> Lines, long Next) Read(long from = 0) { var all = new List<Line>(); var next = Each(from, (l, _) => { if (l != null) all.Add(l); }); return (next < 0 ? [] : all, next); }
    public (int All, int New) Damaged() { var d = new Damage(); if (Each(0, d.See) < 0) throw Shorter(); return Damaged(d); }
    /// <summary>The same when somebody has read the file already: only if he found something it is read again, for a torn line may stand whole before itself too.</summary>
    public (int All, int New) Damaged(Damage d)
    {
        if (d.All > 0 && !d.Sure) { if (Each(d.Searched, (l, s) => { if (l != null) d.Whole(s); }, at => d.Searched = at) < 0) throw Shorter(); d.Sure = true; }
        return (d.All, d.New);
    }
    static IOException Shorter() => new("the journal got shorter while it was read");
}
/// <summary>Lines nobody can read any more, in which an act may have stood. Not a torn one that stands whole elsewhere or is still the last,
/// not a beat. What a person had seen when he opened is told apart: nobody asks him twice.</summary>
public sealed class Damage
{
    readonly List<string> bad = []; int seen;
    public int All => bad.Count;
    public int New => bad.Count - seen;
    /// <summary>The whole file was searched for the whole form of each of them.</summary>
    public bool Sure { get; set; }
    /// <summary>So far; after a failed piece it goes on from there.</summary>
    public long Searched { get; set; }
    public void See(Line? l, string s)
    {
        if (l == null) { if (!(s.Length > 17 && s[17..].StartsWith("{\"beat\""))) { bad.Add(s); (Sure, Searched) = (false, 0); } return; }
        if (l.Life != null) seen = l.Bad ?? 0;
        Whole(s);
    }
    public void Whole(string s) { if (bad.Count > 0) bad.RemoveAll(b => s.StartsWith(b, StringComparison.Ordinal)); }
}

/// <summary>Is the backend open, and do database and journal fit? (SHELL-4, 5, 13). Runs in every copy, each second.</summary>
public sealed class Gate(Work work, JournalFile file, Settings s, ILogger<Gate> log) : BackgroundService
{
    sealed record Row(long Life, bool Open, long Beat, long Written, string? Why, string Home);
    /// <summary>Which database this is: one that was put back has another number, or its PostgreSQL was started anew.</summary>
    const string Here = "(select oid::text from pg_database where datname = current_database()) || ' ' || extract(epoch from pg_postmaster_start_time())::text";
    HashSet<Guid> inFile = []; Damage damage = new();
    readonly SemaphoreSlim one = new(1);
    long read, longest, beat = -1, lives, life, nextBeat, seenBeat, seenWritten;
    bool compared, more;
    /// <summary>The database (<see cref="Here"/>) for which the file was read.</summary>
    string readFor = "";
    /// <summary>Seconds, for the one question that reads the whole table: with the short limit of a request a program with a large journal would never open.</summary>
    const int Long = 120;
    /// <summary>Acts in one go into the file: after a lost journal all of them wait, and a keeper takes 64 MB at most.</summary>
    const int Most = 2000;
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
        try { do await Look(); while (open && more); return open && (mine is not { } m || inFile.Contains(m)); }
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
        // the first look at a journal of years takes a while: before the lock, for the other copies write meanwhile
        if (!compared) await Ahead();
        if (!await Locked()) { await Ahead(); await Locked(); }
    }
    /// <summary>Reads the file and compares it with the database, act by act. What comes later is a small rest, under the lock.</summary>
    async Task Ahead()
    {
        await using (var c = await work.Db.OpenConnectionAsync())
        {
            var (isOpen, now) = await c.QuerySingleAsync<(bool, string)>("select open, " + Here + $" from {s.Books}.gate"); if (!isOpen) return;
            Mine(now);
        }
        // nothing of the database is held here: a connection that waits for the file would be ended
        if (file.Gone || More() < 0 || file.Damaged(damage).New > 0) return;
        await using var d = await work.Db.OpenConnectionAsync(); await using var t = await d.BeginTransactionAsync();
        if (await d.QuerySingleAsync<string>("select " + Here, transaction: t) == readFor) compared = await Differs(d, t) == null;
    }
    /// <summary>False = another database than the last time: nothing we remember of the file counts any more, it is read anew. Only how long it was: put back together with the database it is shorter.</summary>
    bool Mine(string now)
    {
        if (readFor == now) return true;
        if (open) Shut("another database");
        (readFor, compared, longest, inFile, damage, read, beat, lives) = (now, false, Math.Max(longest, read), [], new(), 0, -1, 0); return false;
    }
    /// <summary>False = another database than the last time.</summary>
    async Task<bool> Locked()
    {
        await using var c = await work.Db.OpenConnectionAsync();
        // held over the commit, until the beat is in the file too; if we die, the database lets go of it
        await c.ExecuteAsync($"select pg_advisory_lock({s.GateLock})");
        try { return await Look(c); } finally { if (c.State == System.Data.ConnectionState.Open) await c.ExecuteAsync($"select pg_advisory_unlock({s.GateLock})"); }
    }
    long More() => file.Each(read, (l, s) => { damage.See(l, s); if (l?.Act is { } a) inFile.Add(a.Id); lives = Math.Max(lives, l?.Life ?? 0); beat = Math.Max(beat, l?.Beat ?? 0); }, at => read = at);

    async Task<bool> Look(NpgsqlConnection c)
    {
        // before the transaction, which is ended when it waits for a slow keeper
        var wrong = file.Gone ? "journal-gone" : More() < 0 || read < longest ? "journal-cut" : !compared && file.Damaged(damage).New > 0 ? "journal-damaged" : null;
        long? told = null;
        await using (var t = await c.BeginTransactionAsync())
        {
            var row = await c.QuerySingleAsync<Row>("select life, open, beat, written, why, " + Here + $" as home from {s.Books}.gate", transaction: t);
            if (!Mine(row.Home)) return false;
            if (!row.Open) { Shut(row.Why ?? "shut"); return true; }
            var why = wrong ?? await Misfit(c, t, row);
            if (why != null) { await c.ExecuteAsync($"update {s.Books}.gate set open = false, why = @why", new { why }, t); await t.CommitAsync(); Shut(why); return true; }
            home = row.Home; Interlocked.Exchange(ref life, row.Life);
            var due = (await c.QueryAsync<(long No, Guid Id, DateTime At, string Kind, string Body)>(
                $"select no, id, at, kind, body::text from {s.Books}.journal where not written order by no limit {Most}", transaction: t)).AsList(); more = due.Count == Most;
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
        return true;
    }
    void Shut(string why) { if (open || Why != why) log.LogError("SHUT: {Why}", why); open = false; Why = why; }

    /// <summary>Two marks tell in one row whether we are an old copy: the beat, and how many acts the database has seen written. Only when they
    /// differ from the file are the acts compared one by one. The highest number would not do: two acts can commit in the other order.</summary>
    async Task<string?> Misfit(NpgsqlConnection c, NpgsqlTransaction t, Row row)
    {
        if (lives > row.Life || beat > row.Beat) return "old-copy";
        if (row.Beat > beat + 1 || row.Life > lives) return "journal-short";
        if (compared && row.Written == inFile.Count) return null;
        var why = await Differs(c, t); compared = why == null; return why;
    }
    async Task<string?> Differs(NpgsqlConnection c, NpgsqlTransaction t)
    {
        await c.ExecuteAsync($"set local statement_timeout = {Long * 1000}", transaction: t); var (both, missing) = (0, new List<Guid>());
        foreach (var (id, written) in await c.QueryAsync<(Guid, bool)>($"select id, written from {s.Books}.journal", transaction: t, commandTimeout: Long)) if (inFile.Contains(id)) both++; else if (written) missing.Add(id);
        if (both < inFile.Count) return "old-copy";
        if (missing.Count > 0) More();                // without the lock: another copy wrote them just now
        return missing.All(inFile.Contains) ? null : "journal-short";
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested) { await Push(); try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { return; } }
    }
}
