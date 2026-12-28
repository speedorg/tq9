using System.Security.Cryptography;

namespace Online.Shell;

/// <summary>Everything the program is told from outside (environment variables Online__Name).</summary>
public class Settings
{
    public string World { get; set; } = "";                  // name of this place; stands in every pass, so test passes are worthless for real
    public bool Real { get; set; }                           // true = test logins, stand-in tickets and the movable clock do not exist
    public string Copy { get; set; } = "a";
    public string Database { get; set; } = "";
    public string Journal { get; set; } = "";                // folder of the journal, or the address of its keeper
    public string Keys { get; set; } = "";                   // folder of the keys
    public string Traces { get; set; } = "";
    public double TraceShare { get; set; } = 1;
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; }
    public int StaffPort { get; set; }
    public int Connections { get; set; } = 25;
    public int OldestWords { get; set; } = 1;
    public int BeatSeconds { get; set; } = 60;
    /// <summary>The schema in which this program keeps its gate and its journal.</summary>
    public virtual string Books => "shell";
    /// <summary>The number under which its copies queue for the journal; never changed, else an old and a new copy would write at once.</summary>
    public virtual long GateLock => 7_101;
}

/// <summary>Reads keys from a folder and refuses to go on with a missing, short or example one (SHELL-10).</summary>
public static class KeyFile
{
    static byte[] Read(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) throw new InvalidOperationException($"key {name} is missing");
        byte[] b;
        try { b = Convert.FromHexString(File.ReadAllText(path).Trim()); } catch (FormatException) { throw new InvalidOperationException($"key {name} is not hexadecimal"); }
        if (b.Length != 32) throw new InvalidOperationException($"key {name} has {b.Length} bytes instead of 32");
        if (b.Distinct().Count() < 16) throw new InvalidOperationException($"key {name} looks like an example, not like a random key");
        return b;
    }
    public static byte[][] Read(string folder, params string[] names)
    {
        var all = names.Select(n => Read(folder, n)).ToArray();
        for (var i = 0; i < all.Length; i++)
            for (var j = 0; j < i; j++)
                if (all[i].AsSpan().SequenceEqual(all[j])) throw new InvalidOperationException($"key {names[i]} is the same as {names[j]}: one key, one job");
        return all;
    }
    public static ECDsa? Pem(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) return null;
        var k = ECDsa.Create();
        try { k.ImportFromPem(File.ReadAllText(path)); } catch (Exception e) when (e is ArgumentException or CryptographicException) { throw new InvalidOperationException($"key {name} cannot be read"); }
        bool whole; try { whole = k.ExportParameters(true) is { D: not null } p && p.Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value; } catch (CryptographicException) { whole = false; }
        return whole ? k : throw new InvalidOperationException($"key {name} is not a private key on P-256");
    }
}

/// <summary>Time is handed in (SHELL-7). In a test place it can be moved.</summary>
public sealed class Clock : TimeProvider
{
    long ahead;
    public TimeSpan Ahead => TimeSpan.FromTicks(Interlocked.Read(ref ahead));
    public void Move(TimeSpan by) => Interlocked.Add(ref ahead, by.Ticks);
    public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref ahead));
}

/// <summary>Random numbers are handed in too. Ids are fully random (UUID version 4): they tell no time (PASS-1).</summary>
public class Chance
{
    public virtual byte[] Bytes(int n) => RandomNumberGenerator.GetBytes(n);
    public Guid Id()
    {
        var b = Bytes(16); b[6] = (byte)(b[6] & 0x0F | 0x40); b[8] = (byte)(b[8] & 0x3F | 0x80);
        return new Guid(b, bigEndian: true);
    }
}
