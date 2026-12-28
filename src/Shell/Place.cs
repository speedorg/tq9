using System.Net;
using System.Security.Cryptography;

namespace Online.Shell;

/// <summary>Where the bytes of a journal lie. It can only grow. Whatever goes wrong is an <see cref="IOException"/>.</summary>
public interface IPlace
{
    bool There { get; }
    /// <summary>True only when the place was reached and holds no journal. "Cannot look" is an exception.</summary>
    bool Gone { get; }
    void Create(byte[] first);
    /// <summary>Whole lines at the end, on the disk when this returns. Returns the new length.</summary>
    long Append(byte[] lines);
    long Length { get; }
    /// <summary>Everything from there on, or so many bytes of it; null = it is shorter than that.</summary>
    byte[]? Read(long from, int most = int.MaxValue);
}

/// <summary>A file in a folder of this machine.</summary>
public sealed class FolderPlace(string folder) : IPlace
{
    public string Path { get; } = System.IO.Path.Combine(folder, "journal.txt");
    public bool There => File.Exists(Path);
    /// <summary>"Not there" and "cannot look" are two things: a share that is away for a moment must not shut us for good.</summary>
    public bool Gone => !There && (Directory.Exists(folder) ? true : throw new IOException("the folder of the journal is away"));
    /// <summary>Of the opened file: a share may answer the question about the folder from memory.</summary>
    public long Length { get { using var f = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return f.Length; } }
    public void Create(byte[] first)
    {
        Directory.CreateDirectory(folder);
        using var f = new FileStream(Path, FileMode.CreateNew, FileAccess.Write); f.Write(first); f.Flush(true);
    }
    public long Append(byte[] lines)
    {
        using var f = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var torn = false; if (f.Length > 0) { f.Seek(-1, SeekOrigin.End); torn = f.ReadByte() != '\n'; }                 // a torn line of a killed program stays alone
        f.Seek(0, SeekOrigin.End); f.Write(torn ? [(byte)'\n', .. lines] : lines); f.Flush(true); return f.Position;
    }
    public byte[]? Read(long from, int most = int.MaxValue)
    {
        using var f = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (f.Length < from) return null;
        f.Seek(from, SeekOrigin.Begin); var b = new byte[Math.Min(most, f.Length - from)]; f.ReadExactly(b); return b;
    }
}

/// <summary>The keeper on another machine (src/Keeper). It has no way to change or remove a line, so whoever takes over this machine cannot make us forget (SHELL-15).</summary>
public sealed class KeeperPlace : IPlace, IDisposable
{
    public const int Piece = 1024 * 1024;
    readonly HttpClient http; readonly string name;
    /// <summary>What the keeper expects from whoever writes this journal.</summary>
    public static byte[] KeyOf(byte[] keepers, string journal) => HMACSHA256.HashData(keepers, System.Text.Encoding.UTF8.GetBytes(journal));
    /// <param name="address">http://machine:port/name</param>
    public KeeperPlace(string address, byte[] key)
    {
        var u = new Uri(address); name = u.AbsolutePath.Trim('/');
        http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(2), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { BaseAddress = new Uri(u.GetLeftPart(UriPartial.Authority)), Timeout = TimeSpan.FromSeconds(4) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Keeper " + Convert.ToHexString(key));
    }
    (HttpStatusCode Status, byte[] Body) Send(HttpMethod how, string what, byte[]? body = null)
    {
        try
        {
            using var q = new HttpRequestMessage(how, $"/{name}/{what}") { Content = body == null ? null : new ByteArrayContent(body) };
            using var a = http.Send(q); using var s = a.Content.ReadAsStream(); using var m = new MemoryStream(); s.CopyTo(m);
            return a.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound or HttpStatusCode.RequestedRangeNotSatisfiable or HttpStatusCode.Conflict ? (a.StatusCode, m.ToArray()) : throw new IOException($"the keeper says {(int)a.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new IOException("the keeper of the journal is away: " + e.Message, e); }
    }
    static long Number((HttpStatusCode Status, byte[] Body) a) => a.Status == HttpStatusCode.OK && long.TryParse(System.Text.Encoding.ASCII.GetString(a.Body), out var n) ? n : throw new IOException($"the keeper says {(int)a.Status}");
    public bool There { get { var a = Send(HttpMethod.Get, "length"); if (a.Status == HttpStatusCode.NotFound) return false; Number(a); return true; } }
    public long Length => Number(Send(HttpMethod.Get, "length"));
    public bool Gone => !There;
    public void Create(byte[] first) => Number(Send(HttpMethod.Post, "create", first));
    public long Append(byte[] lines) => Number(Send(HttpMethod.Post, "append", lines));
    /// <summary>In pieces, each with its own time: a journal of years still comes over a slow line.</summary>
    public byte[]? Read(long from, int most = int.MaxValue)
    {
        using var all = new MemoryStream();
        while (true)
        {
            var want = (int)Math.Min(Piece, most - all.Length); var a = Send(HttpMethod.Get, $"from?at={from + all.Length}&most={want}");
            if (a.Status == HttpStatusCode.RequestedRangeNotSatisfiable) return null;
            if (a.Status != HttpStatusCode.OK) throw new IOException($"the keeper says {(int)a.Status}");
            all.Write(a.Body); if (a.Body.Length < want || all.Length >= most) return all.ToArray();
        }
    }
    public void Dispose() => http.Dispose();
}
