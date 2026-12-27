using DbUp;
using DbUp.Engine;
using Online.Shell;

namespace Online;

/// <summary>Runs the steps of db/ that a database has not seen, each once (SHELL-9).</summary>
public static class Migrate
{
    /// <summary>What ran, what is still missing, and why it stopped (null = nothing is missing).</summary>
    public sealed record Report(string[] Ran, string[] Missing, string? Why);

    public static Report Run(string line, IReadOnlyList<Steps.Step>? steps = null)
    {
        steps ??= Steps.All;
        var r = DeployChanges.To.PostgresqlDatabase(line + ";Pooling=false").WithScripts(steps.Select(s => new SqlScript(s.Name, s.Sql))).WithVariablesDisabled().WithTransactionPerScript().LogToNowhere().Build().PerformUpgrade();
        var ran = r.Scripts.Select(s => s.Name).ToArray();
        return new(ran, r.Successful ? [] : [.. steps.Select(s => s.Name).SkipWhile(n => n != r.ErrorScript?.Name)], r.Successful ? null : r.Error.Message);
    }
}
