using System.Diagnostics;
using System.Security.Cryptography;
using DbUp;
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
        try { if (admin == null) { var up = await Up(); if (Given == null) await Sync(up); admin = up; } return admin; } finally { One.Release(); }
    }
    /// <summary>False in the tests: no test pulls the plug of the machine, and nothing else needs the disk to have it. Every test drops databases, and each drop forces a checkpoint over all files of all tests: on a busy disk it took 28 s, in which every query of every test ran into its 5 s (DECISIONS 106). Whoever measures keeps it true. Only our own server: one that is named to us belongs to somebody, and he starts it as he likes.</summary>
    public static bool Durable = true;
    static async Task Sync(string line)
    {
        await using var c = new NpgsqlConnection(line); await c.OpenAsync(); var on = Durable ? "on" : "off";
        await using (var ask = new NpgsqlCommand("show fsync", c)) if ((string)(await ask.ExecuteScalarAsync())! == on) return;
        foreach (var s in new[] { "alter system set fsync = " + on, "select pg_reload_conf()" }) { await using var q = new NpgsqlCommand(s, c); await q.ExecuteNonQueryAsync(); }
    }
    static string? Given => Environment.GetEnvironmentVariable("ONLINE_PG") is { Length: > 0 } g ? g : null;
    static async Task<string> Up()
    {
        if (Given is { } given) return given + ";Pooling=false";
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

    /// <summary>All steps of db/, each once (SHELL-9).</summary>
    public static void Migrate(string line)
    {
        var r = DeployChanges.To.PostgresqlDatabase(line).WithScriptsEmbeddedInAssembly(typeof(Pg).Assembly).WithVariablesDisabled().WithTransactionPerScript().LogToNowhere().Build().PerformUpgrade();
        if (!r.Successful) throw new InvalidOperationException("step " + r.ErrorScript?.Name + ": " + r.Error.Message, r.Error);
    }

    /// <summary>Changes whenever a file in db/ does.</summary>
    public static string Steps { get; } = Convert.ToHexStringLower(SHA256.HashData(typeof(Pg).Assembly.GetManifestResourceNames().Order().SelectMany(n => { using var s = typeof(Pg).Assembly.GetManifestResourceStream(n)!; var b = new byte[s.Length]; s.ReadExactly(b); return b; }).ToArray()))[..10];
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
            foreach (var who in new[] { "door", "till" }) await Do($"do $$ begin create role {who} login; exception when duplicate_object then null; end $$; alter role {who} password '{Password(who)}'");
            if (!(bool)(await Ask($"select exists (select from pg_database where datname = '{template}' and datistemplate)"))!)
            {
                await Do($"drop database if exists {template} with (force)"); await Do($"create database {template}");
                Migrate(With(a, template));
                await Do($"alter database {template} is_template true allow_connections false");
            }
            await Do($"create database {name} template {template}");
            async Task Do(string sql) { await using var q = new NpgsqlCommand(sql, c) { CommandTimeout = 60 }; await q.ExecuteNonQueryAsync(); }
            async Task<object?> Ask(string sql) { await using var q = new NpgsqlCommand(sql, c); return await q.ExecuteScalarAsync(); }
        }
        finally { One.Release(); }
    }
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
            try { await Sql(a, $"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{from}'"); await Sql(a, $"create database {to}_new template {from}"); break; }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && i < 5) { }
        await Drop(to); await Sql(a, $"alter database {to}_new rename to {to}");
    }
}
