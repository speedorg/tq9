using System.Diagnostics;
using System.Text.Json;
using OpenTelemetry;

namespace Online.Shell;

/// <summary>Traces as lines in a file, so that <c>vo trace</c> reads them without a web page (SHELL-11). OpenTelemetry has no file exporter for
/// .NET, only one inside its separate collector program.</summary>
public sealed class TraceFile(string path, long most = 200_000_000) : BaseExporter<Activity>
{
    static readonly HashSet<string> Leave = ["url.query", "url.full", "client.address", "network.peer.address", "user_agent.original", "db.connection_string", "server.address"];
    StreamWriter? w;
    protected override void Dispose(bool disposing) { if (disposing) { w?.Dispose(); w = null; } base.Dispose(disposing); }
    public override ExportResult Export(in Batch<Activity> batch)
    {
        try
        {
            if (w == null || w.BaseStream.Length > most)
            {
                w?.Dispose(); w = null; Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > most) File.Move(path, path + ".1", true);
                w = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite));
            }
            foreach (var a in batch)
                w.WriteLine(JsonSerializer.Serialize(new
                {
                    trace = a.TraceId.ToHexString(), span = a.SpanId.ToHexString(), parent = a.ParentSpanId.ToHexString(), name = a.DisplayName, at = a.StartTimeUtc,
                    ms = Math.Round(a.Duration.TotalMilliseconds, 3), bad = a.Status == ActivityStatusCode.Error,
                    tags = a.TagObjects.Where(t => !Leave.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value?.ToString()), events = a.Events.Select(e => e.Name).ToArray(),
                }));
            w.Flush(); return ExportResult.Success;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { return ExportResult.Failure; }
    }
}
