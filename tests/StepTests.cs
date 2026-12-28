using System.Collections.Concurrent;
using System.Diagnostics;
using Npgsql;
using Online.Contract;
using Online.Kit;
using Online.Shell;

namespace Online.Tests;

/// <summary>SHELL-9 and SHELL-18: a living database is brought up to date.</summary>
public sealed class Migrating
{
    static CancellationToken Stop => TestContext.Current.CancellationToken;
    static async Task<string> Builder(Stack s) => Pg.With(await Pg.Admin(), s.Database, Pg.Builder, Pg.Password(Pg.Builder));
    /// <summary>Never longer than this: a step that waits for ever is what we look for.</summary>
    static async Task<Migrate.Report> Run(Stack s, params Steps.Step[] more) { var line = await Builder(s); return await Task.Run(() => Migrate.Run(line, [.. Steps.All, .. more]), Stop).WaitAsync(TimeSpan.FromSeconds(60), Stop); }
    static string Tokens(int n) => $"""insert into door."OpenIddictTokens" ("Id", "CreationDate", "ExpirationDate", "Status") select 'x' || i, now(), now() + interval '20 days', 'valid' from generate_series(1, {n}) i;""";
    static async Task<string[]> Ran(Stack s) => [.. (await s.Rows("select scriptname from public.schemaversions order by schemaversionsid")).Select(r => (string)r["scriptname"]!)];

    [Fact] public async Task OldPlaceComesUp()
    {
        // a place as it was three steps ago, with something in it
        await using var o = await Own.Make(start: false); var s = o.Stack; await Pg.Drop(s.Database); await Pg.Sql(await Pg.Admin(), $"create database {s.Database} owner {Pg.Builder}");
        Assert.Null(Migrate.Run(await Builder(s), [.. Steps.All.Take(8)]).Why); await s.Sql("update shell.gate set open = true, why = null; " + Tokens(60_000)); var later = Steps.All.Skip(8).Select(x => x.Name).ToArray();
        // today's program changes nothing and lets nobody in, and says that steps are missing
        foreach (var said in await s.StartAll()) { Assert.StartsWith("READY", said); Assert.Contains("steps-missing: 013-steps.sql", said); }
        Assert.Equal(8, (await Ran(s)).Length); Say.Is(Refusals.Shut, await new Client(s).TryEnter(new Person("kim")));
        // the user of the program cannot run them; the user of the steps can, while somebody goes on writing as yesterday's program does
        var (code, answer) = await s.Migrate("door"); Assert.True(code == 4 && answer.Contains("door"), answer); Assert.Equal(8, (await Ran(s)).Length);
        using var over = new CancellationTokenSource(); var slowest = TimeSpan.Zero; var written = 0; var yesterday = Pg.With(await Pg.Admin(), s.Database, "door", Pg.Password("door")) + ";Options=-c statement_timeout=5000 -c lock_timeout=3000";
        var writing = Task.Run(async () =>
        {
            while (!over.IsCancellationRequested) { var w = Stopwatch.StartNew(); await Pg.Sql(yesterday, $"""insert into door."OpenIddictTokens" ("Id", "Status") values ('y{written++}', 'valid')"""); if (w.Elapsed > slowest) slowest = w.Elapsed; }
        }, Stop);
        (code, answer) = await s.Migrate(); await Task.Delay(300, Stop); await over.CancelAsync(); await writing;
        Assert.True(code == 0 && answer.Contains("done: nothing is missing"), answer); foreach (var name in later) Assert.Contains("ran " + name, answer); Assert.True(written > 20 && slowest.TotalSeconds < 3, $"{written} written, the slowest took {slowest}");
        Assert.Equal(60_000, await s.Ask<long>("""select count(*) from door."OpenIddictTokens" where "Id" like 'x%'"""));
        // the copies that waited open by themselves, and a second run does nothing
        foreach (var copy in Stack.Copies) await Later.Until(async () => (await o.C.Get<WellAnswer>("/v1/well", null, copy)).Ok.Open); Say.Yes(await o.C.TryEnter(new Person("kim")));
        var ran = await Ran(s); Assert.Equal(Steps.All.Select(x => x.Name), ran); (code, answer) = await s.Migrate(); Assert.True(code == 0 && answer == "done: nothing is missing", answer); Assert.Equal(ran, await Ran(s));
    }

    [Fact] public async Task PlayersPlayOn()
    {
        // each row of the index costs a moment, as in a table of millions
        await using var o = await Own.Make(); var s = o.Stack; await s.Sql(Tokens(8000) + "create function door.slow(t text) returns text immutable language plpgsql as $$ begin perform pg_sleep(0.0005); return t; end $$");
        using var over = new CancellationTokenSource(); var wrong = new ConcurrentQueue<string>(); var done = 0; var slowest = TimeSpan.Zero; var c = new Client(s);
        var players = Enumerable.Range(0, 6).Select(n => Task.Run(async () =>
        {
            for (var i = 0; !over.IsCancellationRequested; i++)
            {
                var w = Stopwatch.StartNew(); var p = new Person($"player-{n}-{i}"); var a = await c.TryEnter(p); if (a.No != null) { wrong.Enqueue("login: " + a.Refusal); continue; }
                if ((await c.Me(p)) is { No: not null } me) wrong.Enqueue("me: " + me.Refusal); lock (wrong) { done++; if (w.Elapsed > slowest) slowest = w.Elapsed; }
            }
        }, Stop)).ToArray();
        // the first ones wait for a program that has just started: they are not counted
        await Later.Until(() => { lock (wrong) return Task.FromResult(done >= 60 || !wrong.IsEmpty); }, 60); var before = 0; lock (wrong) (slowest, before) = (TimeSpan.Zero, done);
        var took = Stopwatch.StartNew();
        var r = await Run(s, new("900-wider.sql", "alter table door.account add column later text; create table door.later (i int); grant select on door.later to door;"),
            new("901-large.outside.sql", """drop index concurrently if exists door.token_slow; create index concurrently token_slow on door."OpenIddictTokens" (door.slow("Status"));"""));
        var during = done - before; var time = took.Elapsed; await over.CancelAsync(); await Task.WhenAll(players);
        Assert.True(r.Why == null && r.Ran is ["900-wider.sql", "901-large.outside.sql"], r.Why); Assert.True(await s.Ask<bool>("select indisvalid from pg_index where indexrelid = 'door.token_slow'::regclass"));
        Assert.True(wrong.IsEmpty && time.TotalSeconds > 3 && during > 30 && slowest.TotalSeconds < 3, $"{during} players came in {time}, the slowest took {slowest}; {string.Join(", ", wrong.Distinct())}"); Assert.Equal("open", await s.StateOf());
        // steps that a program does not know are no harm: it starts, and it opens after a restore
        await s.StartAgain(); foreach (var copy in Stack.Copies) Assert.True((await c.Get<WellAnswer>("/v1/well", null, copy)).Ok.Open);
        s.KillAll(); var (code, said) = await s.Open(); Assert.True(code == 0, said);
    }

    [Fact] public async Task BusyTableStopsTheStep()
    {
        await using var o = await Own.Make(); var s = o.Stack; var kim = await o.C.Enter("kim"); var step = new Steps.Step("900-half.sql", "create table door.half (i int); alter table door.account add column later text;");
        await using (var x = new NpgsqlConnection(await s.AdminLine()))
        {
            await x.OpenAsync(Stop); await using var held = await x.BeginTransactionAsync(Stop); await using (var q = new NpgsqlCommand("select from door.account", x, held)) await q.ExecuteNonQueryAsync(Stop);
            var running = Run(s, step); var c = new Client(s); var slowest = TimeSpan.Zero;
            while (!running.IsCompleted) { var w = Stopwatch.StartNew(); Say.Yes(await c.Me(kim)); if (w.Elapsed > slowest) slowest = w.Elapsed; }
            var no = await running; Assert.True(no.Why?.Contains("busy") == true && no.Ran is [] && no.Missing is ["900-half.sql"], no.Why); Assert.True(slowest.TotalSeconds < 2.5, "the slowest took " + slowest);
            Assert.False(await s.Ask<bool>("select to_regclass('door.half') is not null"));                                 // nothing of it stays
        }
        // two commands of three seconds: each would do, both together hold what they touched for too long
        Assert.True(await Run(s, new Steps.Step("900-half.sql", "create table door.half (i int); select pg_sleep(3); select pg_sleep(3);")) is { Why: not null, Missing: ["900-half.sql"] }); Assert.False(await s.Ask<bool>("select to_regclass('door.half') is not null"));
        Assert.True(await Run(s, step) is { Why: null, Ran: ["900-half.sql"], Missing: [] });
        // the database sends its own cleaning away after its deadlock_timeout: a step has to wait longer than that
        Assert.Null((await Run(s, step, new Steps.Step("900-patient.sql", "do $$ begin if current_setting('lock_timeout')::interval <= current_setting('deadlock_timeout')::interval then raise 'not patient'; end if; end $$;"))).Why);
        // an index that failed in the middle stays behind, broken: the same step again puts it right
        await s.Sql("insert into door.half values (1), (1)"); var index = new Steps.Step("901-half.outside.sql", "-- one of each\ndrop index concurrently if exists door.half_one;\ncreate unique index concurrently half_one on door.half (i);");
        Assert.True(await Run(s, step, index) is { Why: not null, Missing: ["901-half.outside.sql"] }); await s.Sql("delete from door.half");
        Assert.True(await Run(s, step, index) is { Why: null, Ran: ["901-half.outside.sql"] }); Assert.True(await s.Ask<bool>("select indisvalid from pg_index where indexrelid = 'door.half_one'::regclass"));
        // outside a transaction nothing else is allowed: a half of it would stay
        foreach (var sql in new[] { "alter table door.half add column j int;", "drop index concurrently if exists door.half_one; create index concurrently other on door.half (i);", "drop index concurrently if exists door.other; create index concurrently if not exists other on door.half (i);" })
            Assert.Contains("outside", (await Run(s, step, index, new("902-more.outside.sql", sql))).Why);
        Assert.True(await s.Ask<bool>("select to_regclass('door.half_one') is not null")); Assert.Equal(0, await s.Ask<long>("select count(*) from information_schema.columns where column_name = 'j' and table_name = 'half'"));
    }

    [Fact] public async Task LongStepSaysTryAgain()
    {
        await using var o = await Own.Make(); var s = o.Stack; var kim = await o.C.Enter("kim"); var c = new Client(s);
        var running = Run(s, new Steps.Step("900-long.sql", "alter table door.account add column later text; select pg_sleep(4);"));
        await Later.Until(() => s.Ask<bool>("select exists (select from pg_locks where relation = 'door.account'::regclass and mode = 'AccessExclusiveLock' and granted)"));
        Say.Is(Refusals.TryAgain, await c.Me(kim)); Assert.Null((await running).Why); Say.Yes(await c.Me(kim));
    }

    /// <summary>One that cannot run on the real tables is marked as done by hand, and the next ones run (CONTRIBUTING.md).</summary>
    [Fact] public async Task StepIsSetAside()
    {
        await using var o = await Own.Make(start: false); var s = o.Stack; var (bad, next) = (new Steps.Step("900-bad.sql", "select 1 / 0;"), new Steps.Step("901-next.sql", "create table door.next (i int);"));
        Assert.True(await Run(s, bad, next) is { Why: not null, Ran: [], Missing: ["900-bad.sql", "901-next.sql"] });
        await s.Sql("insert into public.schemaversions (scriptname, applied) values ('900-bad.sql', now())"); Assert.True(await Run(s, bad, next) is { Why: null, Ran: ["901-next.sql"] });
    }

    [Fact] public async Task TwoPeopleAtOnce()
    {
        await using var o = await Own.Make(start: false); var s = o.Stack; var step = new Steps.Step("900-once.sql", "create table door.once (i int); select pg_sleep(3);");
        var both = await Task.WhenAll(Run(s, step), Run(s, step)); Assert.Single(both, r => r is { Why: null, Ran: ["900-once.sql"] }); Assert.Single(both, r => r is { Why: not null, Ran: [] });
    }

    [Fact] public async Task RestoreWithoutSteps()
    {
        // a copy from before the steps is put back: neither the running copies nor the opening by hand go on without them
        await using var o = await Own.Make(); var s = o.Stack; s.KillAll(); await s.Backup(); await s.Sql("delete from public.schemaversions where scriptname = '013-steps.sql'; revoke select on public.schemaversions from door, till", "copy"); await s.StartAgain(); await s.Restore();
        foreach (var copy in Stack.Copies) await Later.Until(() => { using var r = new StreamReader(new FileStream(s.Log(copy), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return Task.FromResult(r.ReadToEnd().Contains("SHUT: steps-missing: 013-steps.sql")); }, 8);
        await Task.Delay(2500, Stop); foreach (var copy in Stack.Copies) Assert.False((await o.C.Get<WellAnswer>("/v1/well", null, copy)).Ok.Open); s.KillAll(); var (code, said) = await s.Open(); Assert.True(code == 4 && said.StartsWith("steps-missing: 013-steps.sql"), said);
        (code, said) = await s.Migrate(); Assert.True(code == 0, said); (code, said) = await s.Open(); Assert.True(code == 0, said); await s.StartAgain(); Say.Yes(await o.C.TryEnter(new Person("kim")));
    }
}
