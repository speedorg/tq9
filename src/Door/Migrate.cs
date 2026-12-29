using System.Text.RegularExpressions;
using DbUp;
using DbUp.Engine;
using Npgsql;
using Online.Shell;

namespace Online;

/// <summary>Runs the steps of db/ that a database has not seen, each once (SHELL-9, SHELL-18). Only by hand, never at a start.</summary>
public static class Migrate
{
    /// <summary>What ran, what is still missing, and why it stopped (null = nothing is missing).</summary>
    public sealed record Report(string[] Ran, string[] Missing, string? Why);

    /// <summary>One index and no other, first removed: one that failed in the middle stays behind broken, and the same step again puts it right.</summary>
    const string Large = @"^\s*(--[^\n]*\n\s*)*drop index concurrently if exists (?<of>\w+)\.(?<name>\w+);\s*create (unique )?index concurrently \k<name> on \k<of>\.[^;]+;\s*$";
    /// <summary>A step waits a second and a half for a table, half a second longer than the database needs to send its own cleaning away: whoever asks after it waits as long. All of it may take five, for it keeps what it has touched until its end. An index beside the players holds up nobody, but it waits for all who are in the middle of something.</summary>
    static string Line(string line, bool outside = false) => new NpgsqlConnectionStringBuilder(line)
    {
        Pooling = false, SearchPath = "public", CommandTimeout = 0, KeepAlive = 10, ApplicationName = "migrate", Options = outside ? "-c lock_timeout=60000 -c statement_timeout=0" : "-c lock_timeout=1500 -c transaction_timeout=5000",
    }.ToString();
    static UpgradeEngine Engine(string line, IEnumerable<Steps.Step> steps, bool outside = false)
    {
        var b = DeployChanges.To.PostgresqlDatabase(Line(line, outside)).WithScripts(steps.Select(s => new SqlScript(s.Name, s.Sql))).WithVariablesDisabled().LogToNowhere();
        return (outside ? b.WithoutTransaction() : b.WithTransactionPerScript()).Build();
    }

    public static Report Run(string line, IReadOnlyList<Steps.Step>? steps = null)
    {
        steps ??= Steps.All; using var c = new NpgsqlConnection(Line(line)); c.Open();
        T Ask<T>(string sql) { using var q = new NpgsqlCommand(sql, c); return (T)q.ExecuteScalar()!; }
        // what somebody else makes, the user of the steps could not change the next time
        if (!Ask<bool>("select pg_get_userbyid(datdba) = current_user from pg_database where datname = current_database()")) return new([], [], $"{Ask<string>("select current_user::text")} is not the user of the steps: this database belongs to another one");
        if (!Ask<bool>("select pg_try_advisory_lock(7104)")) return new([], [], "somebody else is running them at this moment");
        var missing = Engine(line, steps).GetScriptsToExecute().Select(s => s.Name).ToList(); var ran = new List<string>();
        foreach (var s in steps.Where(s => missing.Contains(s.Name)))
        {
            Ask<bool>("select true");                             // still the same database, and still ours alone: else this throws
            var why = s.Outside && !Regex.IsMatch(s.Sql, Large) ? "a step outside a transaction removes and makes one index, and nothing else" : Engine(line, [s], s.Outside).PerformUpgrade() is { Successful: false } r ? Why(r.Error) : null;
            if (why != null) return new([.. ran], [.. missing.Except(ran)], why); ran.Add(s.Name);
        }
        return new([.. ran], [], null);
    }
    static string Why(Exception e) => e.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } p ? "a table was busy for too long: " + p.MessageText : e.GetBaseException().Message;

    /// <summary>For a person: what ran, what is missing. 0 = nothing is missing.</summary>
    public static int Command(string? line)
    {
        if (string.IsNullOrEmpty(line)) return Web.Refused("Database is not set");
        try
        {
            var r = Run(line); foreach (var n in r.Ran) Console.WriteLine("ran " + n); foreach (var n in r.Missing) Console.WriteLine("missing " + n);
            Console.WriteLine(r.Why == null ? "done: nothing is missing" : $"stopped{(r.Missing.Length > 0 ? " at " + r.Missing[0] : "")}: {r.Why}. What ran stays; say migrate again"); return r.Why == null ? 0 : 4;
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException) { Console.WriteLine("stopped: " + e.Message); return 4; }
    }
}
