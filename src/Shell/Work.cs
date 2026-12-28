using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Npgsql;
using Online.Contract;

namespace Online.Shell;

/// <summary>A "no" with its name. Thrown anywhere in an act; nothing of the act stays.</summary>
public sealed class Refuse(string refusal, int status = 400) : Exception(refusal)
{
    public string Refusal => Message;
    public int Status => status;
    public int? RetryAfter { get; init; }
    public string? Case { get; init; }
    public DateTimeOffset? Until { get; init; }
    public string[]? Which { get; init; }
    public string? Life { get; init; }
    public No Say() => new(Message, RetryAfter, Case, Until, Which, Life);
}

/// <summary>One transaction. All acts of one request go through it.</summary>
public sealed class Tx(NpgsqlConnection c, NpgsqlTransaction t, DateTimeOffset now, Chance chance, string books)
{
    public DateTimeOffset Now => now;
    /// <summary>From here on the clock of the database, which all copies of the program share: where a few seconds between two machines would do harm.</summary>
    /// <param name="ahead">Only at a test place: how far its clock was moved.</param>
    public async Task OneClock(TimeSpan ahead) => now = (await One<DateTimeOffset?>("select clock_timestamp()"))!.Value + ahead;
    public Chance Chance => chance;
    /// <summary>The journal row the news of this act hang on.</summary>
    public Guid? Entry { get; private set; }
    /// <summary>Set while the journal is replayed: the row exists already.</summary>
    public bool Replaying { get; init; }

    public Task<int> Do(string sql, object? with = null) => c.ExecuteAsync(sql, with, t);
    /// <param name="seconds">For a long question: how long the answer may take.</param>
    public async Task<T?> One<T>(string sql, object? with = null, int? seconds = null)
    {
        if (typeof(T) != typeof(DateTimeOffset?)) return await c.QuerySingleOrDefaultAsync<T>(sql, with, t, seconds);
        // Dapper hands a single empty time to Utc.Parse, which cannot say "none"
        return await c.ExecuteScalarAsync<object>(sql, with, t, seconds) is DateTime d ? (T)(object)new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)) : default;
    }
    public async Task<List<T>> Many<T>(string sql, object? with = null) => (await c.QueryAsync<T>(sql, with, t)).AsList();

    /// <summary>Must be called while the row of the person or community is held: so the numbers have the order of the acts (SHELL-14).</summary>
    /// <param name="id">The asker's own number of this request, where a late second sending must not count again.</param>
    public async Task Journal(string kind, object body, Guid? id = null)
    {
        if (Replaying) return;
        Entry = id ?? chance.Id();
        await Do($"insert into {books}.journal (id, at, kind, body) values (@Entry, @now, @kind, @body::jsonb)",
            new { Entry, now, kind, body = JsonSerializer.Serialize(body, body.GetType(), JournalFile.Form) });
    }
    /// <summary>Was this request done already? Asked in the journal, which forgets nothing. The same number for something else is a mistake of the asker.</summary>
    public Task<bool> Did(Guid id, string kind, string of, Guid whom) => Did(id, kind, of, whom.ToString());
    public async Task<bool> Did(Guid id, string kind, string of, string whom)
    {
        if (await One<(string Kind, string? Whom)?>($"select kind, body ->> @of from {books}.journal where id = @id", new { id, of }) is not { } r) return false;
        if (r.Kind != kind || r.Whom != whom) throw new Refuse("bad-request");
        Entry = id; return true;
    }
    public void Replays(Guid id) => Entry = id;
}

public sealed class Work(NpgsqlDataSource db, TimeProvider clock, Chance chance, Settings set)
{
    public static readonly ActivitySource Trace = new("Online");
    static Work() { SqlMapper.RemoveTypeMap(typeof(DateTimeOffset)); SqlMapper.RemoveTypeMap(typeof(DateTimeOffset?)); SqlMapper.AddTypeHandler(new Utc()); }
    /// <summary>The database knows only UTC; so do we.</summary>
    sealed class Utc : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public override DateTimeOffset Parse(object v) => v is DateTimeOffset o ? o : new(DateTime.SpecifyKind((DateTime)v, DateTimeKind.Utc));
        public override void SetValue(IDbDataParameter p, DateTimeOffset v) { p.DbType = DbType.DateTimeOffset; p.Value = v.ToUniversalTime(); }
    }
    public NpgsqlDataSource Db => db;

    /// <summary>Yes is said after the commit (SHELL-1). A clash of two acts is tried again, a refusal undoes everything.</summary>
    /// <param name="picture">Only for reading: all it asks shows the books at one moment.</param>
    public async Task<T> In<T>(Func<Tx, Task<T>> act, bool replaying = false, CancellationToken stop = default, bool picture = false)
    {
        for (var turn = 1; ; turn++)
            try
            {
                await using var c = await db.OpenConnectionAsync(stop);
                await using var t = await c.BeginTransactionAsync(picture ? IsolationLevel.RepeatableRead : IsolationLevel.ReadCommitted, stop);
                var r = await act(new Tx(c, t, clock.GetUtcNow(), chance, set.Books) { Replaying = replaying });
                using (Trace.StartActivity("commit")) await t.CommitAsync(CancellationToken.None);
                return r;
            }
            // journal_pkey: two acts under one request number came at the same moment; the second look finds the first (Did)
            catch (PostgresException e) when (turn < 4 && (e.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure || e is { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "journal_pkey" }))
            {
                Activity.Current?.AddEvent(new ActivityEvent("again: " + e.SqlState));
            }
    }
}
