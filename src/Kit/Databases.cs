using Npgsql;

namespace Online.Kit;

/// <summary>The databases of one place: each carries a name that is made once and written down before the first of them is there. Only those are ever dropped.</summary>
static class Databases
{
    /// <summary>A name nobody had before.</summary>
    public static string Fresh(string place) => "online_" + place.Replace('-', '_') + "_" + Guid.NewGuid().ToString("N")[..12];

    public static async Task Create(string main) { await Pg.Create(main); await Sign(main, main); }
    /// <summary>A database without a single step, as at a new place.</summary>
    public static async Task Empty(string main)
    {
        await Drop(main, main); await Pg.Sql(await Pg.Admin(), $"create database {main} owner {Pg.Builder}"); await Sign(main, main);
    }
    /// <summary>A copy as it is this moment (stands for the backup of the host). Nobody may be connected. The old one goes only when the new one stands.</summary>
    public static async Task Copy(string main, string copy, bool restore)
    {
        var (from, to) = restore ? (main + "_" + copy, main) : (main, main + "_" + copy); var a = await Pg.Admin();
        if (!(await Ours(main)).Contains(from)) throw new InvalidOperationException($"no database {from} of this place");
        await Drop(main, to + "_new");
        // a program that still runs comes back each second, sometimes just between the two
        for (var i = 0; ; i++)
            try { await Pg.Sql(a, $"select pg_terminate_backend(pid) from pg_stat_activity where datname = '{from}'"); await Pg.Sql(a, $"create database {to}_new template {from} owner {Pg.Builder}"); break; }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ObjectInUse && i < 5) { }
        await Sign(main, to + "_new"); await Drop(main, to); await Pg.Sql(a, $"alter database {to}_new rename to {to}");
    }
    public static async Task Remove(string main) { foreach (var name in await Ours(main)) await Drop(main, name); }

    static async Task Sign(string main, string name) => await Pg.Sql(await Pg.Admin(), $"comment on database {name} is '{main}'");
    /// <summary>One without a word was begun by us and never finished: nobody else knows the name. One with another word belongs to somebody else.</summary>
    static Task<List<string>> Ours(string main) => !main.StartsWith("online_") ? throw new InvalidOperationException($"'{main}' is no name of a place") :
        Pg.Names($"select datname from pg_database where (datname = '{main}' or starts_with(datname, '{main}_')) and coalesce(shobj_description(oid, 'pg_database'), '{main}') = '{main}'");
    static async Task Drop(string main, string name)
    {
        if ((await Ours(main)).Contains(name)) await Pg.Sql(await Pg.Admin(), $"drop database {name} with (force)");
        else if ((await Pg.Names($"select datname from pg_database where datname = '{name}'")).Count > 0) throw new InvalidOperationException($"the database {name} belongs to somebody else");
    }
}
