using System.Security.Cryptography;
using Online.Shell;

namespace Online.Door;

/// <summary>What only this program is told from outside.</summary>
public sealed class DoorSettings : Settings
{
    public bool BehindProxy { get; set; }                    // only then an address told by the caller counts
    public string Proxy { get; set; } = "";                  // its address, when it runs on another machine
    public uint App { get; set; } = 1000;
    public int PerMinute { get; set; } = 60;                 // logins and registrations per address
    public int TripsPerMinute { get; set; } = 600;           // requests about trips for each community and address it calls from
    public string Till { get; set; } = "";                   // addresses of the copies of the till, with commas; empty = nothing is on sale
    public long VisitCoins { get; set; }                     // coins for a day on which he got a pass (TILL-20); 0 = nobody finds any, and no day is written down
    public string Roots { get; set; } = "";                  // our two open root keys, with a comma: only a list of keys that one of them has signed counts
    public string Relays { get; set; } = "";                 // kinds of address besides ip that a city may name, with commas
    public string[] RootKeys => Roots.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public int DeletionDays { get; set; } = 7;               // so long he can take it back; 0 = he is gone at once
    public int SweepSeconds { get; set; } = 3000;            // how often a copy removes what is over; the first time after a tenth of it
    public int NextAlive { get; set; } = 30;
    public int WordSeconds { get; set; } = 10;               // so far apart are two new hourly words of a city at least
    public int NextPlaying { get; set; } = 300;              // how often the PC of a player says that he is in a city
}

/// <summary>The keys of this program (SHELL-10).</summary>
public sealed class KeyFolder
{
    public static readonly string[] Names = ["seal.key", "hash.key", "challenge.key", "staff.key", "store.key"];
    public string Folder { get; }
    public ECDsa Token { get; }
    public byte[] Seal, Hash, Challenge, Staff, Store;

    public KeyFolder(string folder)
    {
        Folder = folder;
        var all = KeyFile.Read(folder, Names); (Seal, Hash, Challenge, Staff, Store) = (all[0], all[1], all[2], all[3], all[4]);
        Token = Pem("token.pem") ?? throw new InvalidOperationException("key token.pem is missing");
        if (Directory.GetFiles(folder, "bulk-*.pem").Length > 0) throw new InvalidOperationException("the second key lies in the folder of the keys: it must not be on this machine");
        if (Directory.GetFiles(folder, "root*.pem").Length > 0) throw new InvalidOperationException("a root key lies in the folder of the keys: it must not be on this machine");
    }
    public ECDsa? Pem(string name) => KeyFile.Pem(Folder, name);
}
