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
/// <param name="Bad">With a new life: the sums of the damaged lines the person who opened had seen.</param>
/// <param name="Lost">With a new life: acts were lost before it. A copy older than this life misses them too, however often it is put back.</param>
public sealed record Line(Entry? Act = null, long? Beat = null, long? Life = null, string[]? Bad = null, bool? Lost = null);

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

    public static string Sum(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..16];
    static string Write(Line l) { var s = JsonSerializer.Serialize(l, Form); return Sum(s) + " " + s + "\n"; }
    /// <summary>Null = nobody can read it: torn, changed, or no line of ours in spite of a right sum.</summary>
    public static Line? Of(string s)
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
    /// <param name="till">Told after each piece: if the next one fails, go on from there and not from the start: over a bad line a large file would never be done.</param>
    public long Each(long from, Action<Line?, string> see, Action<long>? till = null)
    {
        // only so far as it goes now: with another copy that always writes we would never be done
        var rest = Array.Empty<byte>(); var to = place.Length; if (to < from) return -1;
        while (from + rest.Length < to)
        {
            if (place.Read(from + rest.Length, (int)Math.Min(4 << 20, to - from - rest.Length)) is not { Length: > 0 } b) return -1;
            byte[] all = [.. rest, .. b]; var end = Array.LastIndexOf(all, (byte)'\n') + 1; rest = all[end..]; from += end;
            foreach (var s in Encoding.UTF8.GetString(all, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries)) see(Of(s), s);
            till?.Invoke(from);
        }
        return from;
    }
    /// <summary>What stands behind the last whole line: a program was killed while it wrote, or somebody cut the file.</summary>
    public string Tail(long from) => Encoding.UTF8.GetString(place.Read(from) ?? throw Shorter());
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
    /// <summary>More are not counted: that is no longer a journal with a few bad lines.</summary>
    public const int Most = 10_000;
    readonly List<string> bad = []; HashSet<string> seen = [];
    public bool TooMany { get; private set; }
    public int All => bad.Count;
    public int New => TooMany ? Most : bad.Count(b => !seen.Contains(JournalFile.Sum(b)));
    public string[] Sums => [.. bad.Select(JournalFile.Sum).Distinct()];
    /// <summary>The whole file was searched for the whole form of each of them.</summary>
    public bool Sure { get; set; }
    /// <summary>So far; after a failed piece it goes on from there.</summary>
    public long Searched { get; set; }
    public void See(Line? l, string s)
    {
        if (l == null) { if (!(s.Length > 17 && s[17..].StartsWith("{\"beat\""))) { if (bad.Count < Most) bad.Add(s); else TooMany = true; (Sure, Searched) = (false, 0); } return; }
        if (l.Life != null) seen = [.. l.Bad ?? []];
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
    HashSet<Guid> inFile = [], before = []; Damage damage = new();
    readonly SemaphoreSlim one = new(1);
    long read, lifeFor, beat = -1, beatBefore = -1, lives, life, nextBeat, seenBeat, seenWritten, started, done;
    bool compared, more, good;
    /// <summary>The database (<see cref="Here"/>) for which the file was read, <see cref="lifeFor"/> its life. <see cref="before"/>: what stood in the file when we looked at another one, and how far the beat was: between two acts somebody may have logged out.</summary>
    string readFor = "";
    /// <summary>Seconds, for the one question that reads the whole table: with the short limit of a request a program with a large journal would never open.</summary>
    const int Long = 120;
    /// <summary>Acts in one go into the file: after a lost journal all of them wait, and a keeper takes only so much at once.</summary>
    const int Most = 2000, MostBytes = 1 << 20;
    volatile string home = "";
    volatile bool open;
    public bool Open => open;
    public string Why { get; private set; } = "starting";
    public long Life => Interlocked.Read(ref life);

    /// <summary>Writes what is waiting. True = we are open and everything committed before this call is in the file.</summary>
    /// <param name="mine">The act that waits: if an old copy took the database's place meanwhile, it is in no file.</param>
    public async Task<bool> Push(Guid? mine = null)
    {
        // many wait at once, and one look writes for all of them: whoever came before it started has nothing left to do
        var came = Interlocked.Read(ref started); await one.WaitAsync();
        try
        {
            // also when it failed: with the journal away the last of fifty would else hear so after fifty times the wait
            if (done <= came) { good = false; done = Interlocked.Increment(ref started); do await Look(); while (more); good = open; }
            return good && (mine is not { } m || inFile.Contains(m));
        }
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
        // before anything else is asked: without its steps the database may not even have what we ask for (SHELL-9)
        if (!open) { await using var c = await work.Db.OpenConnectionAsync(); if (await Lacks(c)) return; }
        // the first look at a journal of years takes a while: before the lock, for the other copies write meanwhile
        if (!compared) await Ahead();
        if (!await Locked()) { await Ahead(); await Locked(); }
    }
    /// <summary>A database without all our steps stays shut, and opens by itself when somebody ran them.</summary>
    async Task<bool> Lacks(NpgsqlConnection c)
    {
        if (await Steps.Missing(c) is not { } steps) return false;
        more = false; Shut("steps-missing: " + steps); return true;
    }
    /// <summary>Reads the file and compares it with the database, act by act. What comes later is a small rest, under the lock.</summary>
    async Task Ahead()
    {
        await using (var c = await work.Db.OpenConnectionAsync())
        {
            var (now, itsLife) = await c.QuerySingleAsync<(string, long)>("select " + Here + $", life from {s.Books}.gate"); Mine(now, itsLife);
        }
        // nothing of the database is held here: a connection that waits for the file would be ended
        if (file.Gone || More() < 0 || file.Damaged(damage).New > 0) return;
        await using var d = await work.Db.OpenConnectionAsync(); await using var t = await d.BeginTransactionAsync();
        if (await d.QuerySingleAsync<bool>("select open and life = @lifeFor and " + Here + $" = @readFor from {s.Books}.gate", new { lifeFor, readFor }, t)) compared = await Differs(d, t) == null;
    }
    /// <summary>False = another database than the last time, or a person has opened it anew: nothing we remember of the file counts any more, it is read again.
    /// Without a new life everything that stood in it must still be there: a journal put back together with the database would fit.</summary>
    bool Mine(string now, long itsLife)
    {
        if (readFor == now && lifeFor == itsLife) return true;
        if (open) Shut("another database");
        if (itsLife > lifeFor) (before, beatBefore) = ([], -1); else { before.UnionWith(inFile); beatBefore = Math.Max(beatBefore, beat); }
        (readFor, lifeFor, compared, inFile, damage, read, beat, lives) = (now, itsLife, false, [], new(), 0, -1, 0); return false;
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
        more = false;
        // before the transaction, which is ended when it waits for a slow keeper
        var wrong = file.Gone ? "journal-gone" : More() < 0 ? "journal-cut" : !compared && file.Damaged(damage).New > 0 ? "journal-damaged" : beat < beatBefore || !before.IsSubsetOf(inFile) ? "journal-cut" : null;
        long? told = null;
        await using (var t = await c.BeginTransactionAsync())
        {
            var row = await c.QuerySingleAsync<Row>("select life, open, beat, written, why, " + Here + $" as home from {s.Books}.gate", transaction: t);
            if (!Mine(row.Home, row.Life)) return false;
            if (!row.Open) { Shut(row.Why ?? "shut"); return true; }
            if (!open && await Lacks(c)) return true;                // once more: it may be another database than a moment ago
            var why = wrong ?? await Misfit(c, t, row);
            if (why != null) { await c.ExecuteAsync($"update {s.Books}.gate set open = false, why = @why", new { why }, t); await t.CommitAsync(); Shut(why); return true; }
            (before, beatBefore) = ([], -1);
            var due = (await c.QueryAsync<(long No, Guid Id, DateTime At, string Kind, string Body)>(
                $"select no, id, at, kind, body::text from {s.Books}.journal where not written order by no limit {Most}", transaction: t)).AsList();
            var (found, size) = (due.Count, 0); due = [.. due.TakeWhile((d, i) => (size += d.Body.Length) < MostBytes || i == 0)]; more = found == Most || due.Count < found;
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
            // a request asks for the database we know: until everything that waited is written, that is none
            if (!more) { home = row.Home; Interlocked.Exchange(ref life, row.Life); }
            if (!more && !open) { open = true; Why = "open"; log.LogInformation("open, life {Life}", row.Life); }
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
