using System.Diagnostics;
using Online.Kit;

namespace Online.Tests;

/// <summary>SHELL-9, SHELL-18: what tools/steps.sh lets into db/, tried in a small repository of its own.</summary>
public sealed class StepGuard : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("steps").FullName;
    public StepGuard()
    {
        Directory.CreateDirectory(Path.Combine(folder, "tools")); Directory.CreateDirectory(Path.Combine(folder, "db"));
        File.Copy(Path.Combine(Pg.Root, "tools", "steps.sh"), Path.Combine(folder, "tools", "steps.sh"));
        Write("001-first.sql", "create table a (i int); create index old on door.a (i);"); Write("002-second.sql", "select 1;");
        Git("init", "-q"); Git("config", "user.name", "tester"); Git("config", "user.email", "tester@localhost"); Git("config", "commit.gpgsign", "false"); Git("config", "core.autocrlf", "false"); Commit(); Git("tag", "main-before");
    }
    public void Dispose() { foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(folder, true); }
    void Write(string name, string sql) => File.WriteAllText(Path.Combine(folder, "db", name), sql);
    void Commit() { Git("add", "-A"); Git("commit", "-q", "-m", "x"); }
    void Git(params string[] words) { var (code, said) = Run("git", words); Assert.True(code == 0, said); }
    (int Code, string Said) Run(string program, params string[] words)
    {
        using var p = Process.Start(new ProcessStartInfo(program, words) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var wrong = p.StandardError.ReadToEndAsync(); var said = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return (p.ExitCode, said + wrong.Result);
    }
    (int Code, string Said) Try(string name, string sql, string of = "main-before") { Git("checkout", "-q", "main-before"); Write(name, sql); Commit(); return Run("bash", "tools/steps.sh", of); }

    [Theory]
    [InlineData("003-new.sql", "alter table a add b int; -- commit; here\n/* rollback; */ select 1;")]
    [InlineData("003-new.sql", "do $$ begin perform 1; end; $$; comment on table a is 'one; commit; two';")]
    [InlineData("003-new.sql", "create table commits (ending int);")]
    [InlineData("003-new.outside.sql", "drop index concurrently if exists door.words;\ncreate index concurrently words on door.a (i);")]
    public void Good(string name, string sql) { var (code, said) = Try(name, sql); Assert.True(code == 0, said); }

    [Theory]
    [InlineData("must stay", "001-first.sql", "select 2;")]
    [InlineData("higher number", "002-other.sql", "select 2;")]
    [InlineData("is called", "3-new.sql", "select 2;")]
    [InlineData("one transaction", "003-new.sql", "select 1;\ncommit")]
    [InlineData("one transaction", "003-new.sql", "create table b (i int); END; select 1;")]
    [InlineData("one transaction", "003-new.sql", "comment on table a is 'x -- y'; commit;")]
    [InlineData("one transaction", "003-new.sql", "comment on table a is e'it\\'s'; commit; select 'x';")]
    [InlineData("one transaction", "003-new.sql", "/* one -- two */ commit;")]
    [InlineData("one transaction", "003-new.sql", "select 1 where 'a' like'\\'; commit; select '';")]
    [InlineData("inside a comment", "003-new.sql", "/* a /* b */ isn't */ commit; select 'x';")]
    [InlineData("how long", "003-new.sql", "set lock_timeout = 0;")]
    [InlineData("how long", "003-new.sql", "/* old -- new */ set transaction_timeout = 0;")]
    [InlineData("how long", "003-new.sql", "select set_config('lock' || '_timeout', '0', true);")]
    [InlineData("would remove it", "003-new.outside.sql", "drop index concurrently if exists door.old;\ncreate index concurrently old on door.a (i);")]
    public void Bad(string why, string name, string sql) { var (code, said) = Try(name, sql); Assert.True(code == 1 && said.Contains(why), $"{code} {said}"); }

    [Fact] public void NothingToCompareWithIsANo() => Assert.Equal(1, Try("003-new.sql", "select 1;", "no-such-commit").Code);
}
