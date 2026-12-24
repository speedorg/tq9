using System.Security.Cryptography;
using System.Text.Json;
using Online.Contract;
using Online.Shell;

namespace Online.Door;

/// <summary>Our signing keys (KEY-2 to 4). The list of them is a text that a root has signed somewhere else and that a person puts into the folder of the keys, as keys.jws. This program never sees a root.</summary>
public sealed class Signers(KeyFolder folder, DoorSettings set, ILogger<Signers> log)
{
    public const string File = "keys.jws";
    const string Seen = "keys-seen.json";                            // the newest list and every withdrawn name we ever took: a start with an older file must not bring one back
    static readonly string[] Needed = [Kinds.Pass, Kinds.Orders, Kinds.Cities];
    sealed record Ring(string Kid, string Public, ECDsa Key);
    /// <summary>The list and the keys that go with it, always changed together.</summary>
    sealed record Now(string Text, Dictionary<string, Ring> Rings);
    readonly KeyBook book = new(set.World, set.RootKeys, KeysMemory.None);
    volatile Now? now; string? told;

    /// <summary>The signed list. Not read yet is not "there are none".</summary>
    public string Keys => now?.Text ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    public bool Ready => now is { } n && Needed.All(n.Rings.ContainsKey);

    /// <summary>Every few seconds, one caller: a new list, and for each kind the first key of it that is not withdrawn and whose other half lies here.</summary>
    public void Load()
    {
        var wrong = new List<string>(); string path = Path.Combine(folder.Folder, File), seen = Path.Combine(folder.Folder, Seen); var had = System.IO.File.Exists(seen) ? System.IO.File.ReadAllText(seen) : "";
        if (had != "") try { book.Learn(JsonSerializer.Deserialize(had, Json.Default.KeysMemory)!); } catch (JsonException) { wrong.Add(Seen + " is broken"); }
        if (!System.IO.File.Exists(path)) wrong.Add(File + " is missing");
        else if (System.IO.File.ReadAllText(path).Trim() is var text && text != book.Text && book.Take(text) is { } no) wrong.Add($"{File} is not taken: {no}");
        var m = book.Memory(); Array.Sort(m.Withdrawn, StringComparer.Ordinal); var next = JsonSerializer.Serialize(m, Json.Default.KeysMemory);
        // first on the disk, then in use
        if (next != had && book.Text != "") { var mine = $"{seen}.{Environment.ProcessId}"; System.IO.File.WriteAllText(mine, next); System.IO.File.Move(mine, seen, true); }

        var rings = new Dictionary<string, Ring>();
        foreach (var kind in Needed)
        {
            foreach (var k in book.Rows.Where(k => k.Kind == kind && !book.Withdrawn(k.Kid)))
                if (Find(k, wrong) is { } ring) { rings[kind] = ring; break; }
            if (!rings.ContainsKey(kind)) wrong.Add("no key for " + kind);
        }
        if (book.Text != "") now = new(book.Text, rings);
        var said = string.Join("; ", wrong); if (told != said && said != "") log.LogWarning("signing keys: {What}", said); told = said;
    }
    Ring? Find(KeyRow k, List<string> wrong)
    {
        if (now?.Rings.GetValueOrDefault(k.Kind) is { } had && had.Kid == k.Kid && had.Public == k.Public) return had;
        var name = $"{k.Kind}-{k.Kid}.pem"; ECDsa? key;
        try { key = folder.Pem(name); } catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or ArgumentException) { wrong.Add($"{name}: {e.Message}"); return null; }
        if (key == null) return null;                                // not here yet: the list goes out first, the other half follows
        if (Paper.Text(key.ExportSubjectPublicKeyInfo()) == k.Public) return new(k.Kid, k.Public, key);
        key.Dispose(); wrong.Add(name + " is another key than the one in the list"); return null;
    }

    /// <summary>The signed text and the list of keys that knows its key.</summary>
    public (string Keys, string Text) Both(string kind, byte[] body)
    {
        if (now is not { } n || !n.Rings.TryGetValue(kind, out var r)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
        lock (r) return (n.Text, Signed.Write(kind, r.Kid, r.Key, body));
    }
}
