using System.Diagnostics;
using System.Security.Cryptography;
using Npgsql;

namespace Online.Kit;

/// <summary>Where PostgreSQL 18 is: ONLINE_PG (an administrator's connection string), or ONLINE_PGBIN (folder with its programs), else a container in Docker.</summary>
public static class Pg
{
    public const int Port = 5480;
    const string Container = "online-pg", Image = "postgres:18-alpine";
    static readonly SemaphoreSlim One = new(1);
    static string? admin;

    public static string Root { get; } = Find();
    static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "Online.slnx"))) return d.FullName;
        throw new InvalidOperationException("Online.slnx not found above " + AppContext.BaseDirectory);
    }
    public static string Run => Path.Combine(Root, "run");
    /// <summary>A password that is made once and stays in run/, which git ignores.</summary>
    public static string Password(string who)
    {
        var f = Path.Combine(Run, "pg", who + ".txt");
        if (!File.Exists(f)) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, Convert.ToHexString(RandomNumberGenerator.GetBytes(16))); }
        return File.ReadAllText(f);
    }

    public static async Task<string> Admin()
    {
        if (admin != null) return admin;
        await One.WaitAsync();
        try { return admin ??= await Up(); } finally { One.Release(); }
    }
    static async Task<string> Up()
    {
        if (Environment.GetEnvironmentVariable("ONLINE_PG") is { Length: > 0 } given) return given + ";Pooling=false";
        var line = $"Host=127.0.0.1;Port={Port};Username=postgres;Password={Password("postgres")};Database=postgres;Timeout=5;Pooling=false;Include Error Detail=true";
        if (await Answers(line)) return line;
        if (Environment.GetEnvironmentVariable("ONLINE_PGBIN") is { Length: > 0 } bin)
        {
            var data = Path.Combine(Run, "pg", "data");
            if (!Directory.Exists(data)) Do(Path.Combine(bin, "initdb"), "-D", data, "-U", "postgres", "-A", "scram-sha-256", "-E", "UTF8", "--locale=C", "--pwfile", Path.Combine(Run, "pg", "postgres.txt"));
            Do(Path.Combine(bin, "pg_ctl"), "start", "-w", "-D", data, "-l", Path.Combine(Run, "pg", "log.txt"), "-o", $"-p {Port} -c listen_addresses=127.0.0.1 -c max_connections=400 -c shared_buffers=512MB");
        }
        else if (Do("docker", false, "start", Container) != 0)
            Do("docker", "run", "-d", "--name", Container, "--memory", "1g", "-p", $"127.0.0.1:{Port}:5432", "-e", "POSTGRES_PASSWORD=" + Password("postgres"), Image, "-c", "max_connections=400");
        for (var i = 0; i < 120; i++) { if (await Answers(line)) return line; await Task.Delay(500); }
        throw new InvalidOperationException("PostgreSQL does not answer on port " + Port);
    }
    static async Task<bool> Answers(string line)
    {
        try { await using var c = new NpgsqlConnection(line); await c.OpenAsync(); return true; } catch (Exception e) when (e is NpgsqlException or TimeoutException) { return false; }
    }
    static void Do(string program, params string[] with) { if (Do(program, true, with) != 0) throw new InvalidOperationException($"{program} {with[0]} failed"); }
    static int Do(string program, bool loud, params string[] with)
    {
        // its output is not caught: pg_ctl leaves a child behind that would hold the pipe for ever
        using var p = Process.Start(new ProcessStartInfo(program, with) { WorkingDirectory = Path.Combine(Run, "pg"), UseShellExecute = false, CreateNoWindow = !loud, RedirectStandardError = !loud, RedirectStandardOutput = !loud })!;
        p.WaitForExit(); return p.ExitCode;
    }

    public static string With(string line, string database, string? user = null, string? password = null)
    {
        var b = new NpgsqlConnectionStringBuilder(line) { Database = database };
        if (user != null) (b.Username, b.Password, b.Pooling) = (user, password, true);      // the program keeps its connections; the kit does not
        return b.ToString();
    }
    public static async Task Sql(string line, string sql)
    {
        await using var c = new NpgsqlConnection(line); await c.OpenAsync();
        await using var q = new NpgsqlCommand(sql, c) { CommandTimeout = 60 }; await q.ExecuteNonQueryAsync();
    }

    /// <summary>The user of the steps: the database is his, and no program that serves has his password.</summary>
    public const string Builder = "steps";
    /// <summary>Changes whenever a file in db/ does.</summary>
    public static string Steps { get; } = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Concat(Shell.Steps.All.Select(x => x.Name + x.Sql)))))[..10];
    /// <summary>A new database. The steps run once into a template; every further one is a copy of it.</summary>
    public static async Task Create(string name)
    {
        var a = await Admin(); await One.WaitAsync();
        try
        {
            var sum = Steps;
            var template = "online_template_" + sum;
            await using var c = new NpgsqlConnection(With(a, "postgres")); await c.OpenAsync();
            await Do("select pg_advisory_lock(7100)");
            foreach (var who in new[] { "door", "till", Builder }) await Do($"do $$ begin create role {who} login; exception when duplicate_object then null; end $$; alter role {who} password '{Password(who)}'");
            if (!(bool)(await Ask($"select exists (select from pg_database where datname = '{template}' and datistemplate)"))!)
            {
                await Do($"drop database if exists {template} with (force)"); await Do($"create database {template} owner {Builder}");
                if (Online.Migrate.Run(With(a, template, Builder, Password(Builder))) is { Why: { } why } r) throw new InvalidOperationException($"step {r.Missing.FirstOrDefault()}: {why}");
                await Do($"alter database {template} is_template true allow_connections false");
            }
            await Do($"create database {name} template {template} owner {Builder}");
            async Task Do(string sql) { await using var q = new NpgsqlCommand(sql, c) { CommandTimeout = 60 }; await q.ExecuteNonQueryAsync(); }
            async Task<object?> Ask(string sql) { await using var q = new NpgsqlCommand(sql, c); return await q.ExecuteScalarAsync(); }
        }
        finally { One.Release(); }
    }
    /// <summary>A database without a single step, as at a new place.</summary>
    public static async Task Empty(string name) { await Drop(name); await Sql(await Admin(), $"create database {name} owner {Builder}"); }
    /// <summary>Asked of the server itself, so it works also when our own database is gone.</summary>
    public static async Task<List<string>> Names(string sql)
    {
        await using var c = new NpgsqlConnection(With(await Admin(), "postgres")); await c.OpenAsync(); await using var q = new NpgsqlCommand(sql, c); await using var r = await q.ExecuteReaderAsync();
        var all = new List<string>(); while (await r.ReadAsync()) all.Add(r.GetString(0)); return all;
    }
    public static async Task Drop(string name) => await Sql(await Admin(), $"drop database if exists {name} with (force)");
    /// <summary>A copy as it is this moment (stands for the backup of the host). Nobody may be connected. The old one goes only when the new one stands.</summary>
    public static async Task Copy(string from, string to)
    {
        var a = await Admin();
        await Drop(to + "_new");
        // a program that still runs comes back each second, sometimes just between the two
        for (var i = 0; ; i++)
            try { await Sql(a, $"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{from}'"); await Sql(a, $"create database {to}_new template {from} owner {Builder}"); break; }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && i < 5) { }
        await Drop(to); await Sql(a, $"alter database {to}_new rename to {to}");
    }
}
