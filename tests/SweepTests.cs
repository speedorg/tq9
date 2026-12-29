using System.Diagnostics;
using Npgsql;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>DOOR-12: what is over is removed however much of it there is, and nothing else is.</summary>
public sealed class Sweeping
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    /// <summary>Rows of every kind: with a z they may go, with an a they stay. More than a batch of each, and those that stay come first.</summary>
    const string Rows = """
        insert into door."OpenIddictAuthorizations" ("Id", "CreationDate", "Status") select 'a' || i, now() - interval '29 days', 'valid' from generate_series(1, 2500) i
            union all select 'z' || i, now() - interval '40 days', 'valid' from generate_series(1, 2500) i union all select 'zz' || i, now() - interval '2 days', 'valid' from generate_series(1, 1500) i
            union all select 'aa' || i, now() - interval '1 hour', 'valid' from generate_series(1, 100) i;
        insert into door."OpenIddictTokens" ("Id", "AuthorizationId", "CreationDate", "ExpirationDate", "RedemptionDate", "Status") select 'a' || i, 'a' || i, now() - interval '29 days', now() + interval '1 day', now() - interval '28 days', 'redeemed' from generate_series(1, 2500) i
            union all select 'z' || i, 'z' || (i % 2500 + 1), now() - interval '40 days', now() - interval '10 days' + i * interval '1 second', null, 'valid' from generate_series(1, 60000) i;
        insert into door.login_hash (hash, now_account) select convert_to(k || i, 'UTF8'), case when k = 'aa' then gen_random_uuid() end from unnest(array['a', 'aa', 'ab', 'z', 'zb']) k, generate_series(1, 1500) i;
        insert into door.gone_account (account, hash, kept_until) select gen_random_uuid(), convert_to(k || i, 'UTF8'), now() + case k when 'a' then interval '5 days' else interval '-1 day' end from unnest(array['a', 'z']) k, generate_series(1, 1500) i;
        insert into door.shut_by (hash, case_id, account, until) select convert_to(k || i, 'UTF8'), gen_random_uuid(), gen_random_uuid(), case k when 'ab' then '9999-12-31' else now() - interval '1 day' end from unnest(array['ab', 'zb']) k, generate_series(1, 1500) i;
        insert into door.used_challenge (hash, until) select convert_to(k || i, 'UTF8'), now() + case k when 'a' then interval '1 day' else interval '-1 day' end from unnest(array['a', 'z']) k, generate_series(1, 1500) i;
        insert into door.buying (id, account, began) select (case k when 'a' then 'a' else 'f' end || substr(gen_random_uuid()::text, 2))::uuid, gen_random_uuid(), now() - case k when 'a' then interval '0' else interval '2 hours' end from unnest(array['a', 'z']) k, generate_series(1, 1500) i;
        insert into door.visit (account, day, coins, told, ask_at) select (case k when 'a' then 'a' else 'f' end || substr(gen_random_uuid()::text, 2))::uuid, now()::date - 4, 10, true, now() - case k when 'a' then interval '2 days' else interval '4 days' end from unnest(array['a', 'z']) k, generate_series(1, 1500) i;
        insert into door.visit (account, day, coins, told, ask_at) select ('b' || substr(gen_random_uuid()::text, 2))::uuid, now()::date - 4, 10, false, now() - interval '4 days' from generate_series(1, 3);
        """;
    /// <summary>How many rows of each table have this letter.</summary>
    static async Task<string> Count(Stack s, char of) => (await s.Ask<string>($"""
        select concat_ws(' ', (select count(*) from door."OpenIddictTokens" where "Id" like '{of}%'), (select count(*) from door."OpenIddictAuthorizations" where "Id" like '{of}%'), (select count(*) from door.login_hash where get_byte(hash, 0) = ascii('{of}')),
            (select count(*) from door.gone_account where get_byte(hash, 0) = ascii('{of}')), (select count(*) from door.shut_by where get_byte(hash, 0) = ascii('{of}')), (select count(*) from door.used_challenge where get_byte(hash, 0) = ascii('{of}')),
            (select count(*) from door.buying where id::text like '{(of == 'a' ? 'a' : 'f')}%'), (select count(*) from door.visit where account::text like '{(of == 'a' ? 'a' : 'f')}%'))
        """))!;
    static string Said(Stack s) => string.Join("\n", Stack.Copies.SelectMany(copy => { using var r = new StreamReader(new FileStream(s.Log(copy), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return r.ReadToEnd().Split('\n').Where(l => l.Contains("round: ") || l.Contains("sweep: ")).Distinct(); }));

    [Fact] public async Task EndsHoweverMuchThereIs()
    {
        await using var o = await Own.Make(new() { ["SweepSeconds"] = "50" }, start: false); var s = o.Stack; await s.Sql(Rows);
        // each row costs half a thousandth of a second, as on a disk that is busy: so 60,000 stand for the millions of a month
        await s.Sql("""create function door.slow() returns trigger language plpgsql as $$ begin perform pg_sleep(0.0005); return old; end $$; create trigger slow before delete on door."OpenIddictTokens" for each row execute function door.slow()""");
        var stays = await Count(s, 'a'); Assert.Equal("2500 2600 4500 1500 1500 1500 1500 1500", stays); foreach (var said in await s.StartAll()) Assert.StartsWith("READY", said);
        var w = Stopwatch.StartNew(); var goes = ""; var oldest = TimeSpan.Zero; var lists = Stack.Copies.ToDictionary(c => c, _ => (Text: "", Since: TimeSpan.Zero));
        while (w.Elapsed.TotalSeconds < 100 && (goes = await Count(s, 'z')) != "0 0 0 0 0 0 0 0")
        {
            foreach (var copy in Stack.Copies)
            {
                var text = (await o.C.Get<ServersAnswer>("/v1/servers", null, copy)).Ok.Cities; if (w.Elapsed - lists[copy].Since is var age && age > oldest) oldest = age;
                if (text != lists[copy].Text) lists[copy] = (text, w.Elapsed);
            }
            await Task.Delay(300, Stop);
        }
        Assert.True(goes == "0 0 0 0 0 0 0 0" && oldest.TotalSeconds < 12, $"after {w.Elapsed.TotalSeconds:0} s still there: {goes}; the oldest list was {oldest.TotalSeconds:0} s old; the programs said: {Said(s)}");
        Assert.Equal(stays, await Count(s, 'a')); Assert.Equal(3, await s.Ask<long>("select count(*) from door.visit where account::text like 'b%'"));       // days the till was not told
    }
    [Fact] public async Task NobodyWaits()
    {
        // somebody holds two rows that may go, as another copy does: the others go all the same, and these the next time
        await using var o = await Own.Make(new() { ["SweepSeconds"] = "20" }, start: false); var s = o.Stack; await s.Sql(Rows + """update door."OpenIddictTokens" set "AuthorizationId" = null where "Id" = 'z1'; delete from door.gone_account where hash = 'z1'""");
        await using var x = new NpgsqlConnection(await s.AdminLine()); await x.OpenAsync(Stop); await using var held = await x.BeginTransactionAsync(Stop);
        await using (var q = new NpgsqlCommand("""select from door."OpenIddictTokens" where "Id" = 'z1' for update; select from door.login_hash where hash = 'z1' for update""", x, held)) await q.ExecuteNonQueryAsync(Stop);
        foreach (var said in await s.StartAll()) Assert.StartsWith("READY", said);
        async Task Left(string rows) { var goes = ""; for (var i = 0; i < 200 && (goes = await Count(s, 'z')) != rows; i++) await Task.Delay(200, Stop); Assert.True(goes == rows, $"still there: {goes}; the programs said: {Said(s)}"); }
        await Left("1 0 1 0 0 0 0 0"); Assert.DoesNotContain("55P03", Said(s)); await held.RollbackAsync(Stop); await Left("0 0 0 0 0 0 0 0");
    }
}
