using System.Security.Cryptography;
using Online.Contract;
using Online.Shell;

namespace Online.Door;

/// <summary>Our signing keys (KEY-2 to 5). The list of them is a text that a root has signed somewhere else and that a person puts into the folder of the keys, as keys.jws. This program never sees a root.</summary>
public sealed class Signers(KeyFolder folder, DoorSettings set, ILogger<Signers> log)
{
    public const string File = "keys.jws";
    static readonly string[] Needed = [Kinds.Pass, Kinds.Orders, Kinds.Cities];
    sealed record Ring(string Kid, ECDsa Key);
    readonly KeyBook book = new(set.World, set.RootKeys, KeysMemory.None);
    volatile Dictionary<string, Ring> rings = [];
    volatile string? text; string? told;

    /// <summary>The signed list. Not read yet is not "there are none".</summary>
    public string Keys => text ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    public bool Ready => Needed.All(rings.ContainsKey);

    /// <summary>Every few seconds, one caller: a new list, and for each kind the first key of it that is not withdrawn and whose other half lies here.</summary>
    public void Load()
    {
        var path = Path.Combine(folder.Folder, File); if (!System.IO.File.Exists(path)) { Say([$"{File} is missing"]); return; }
        var wrong = new List<string>(); var now = System.IO.File.ReadAllText(path).Trim();
        if (now != book.Text && book.Take(now) is { } no) wrong.Add($"{File} is not taken: {no}");
        var next = new Dictionary<string, Ring>();
        foreach (var kind in Needed)
            foreach (var k in book.Rows.Where(k => k.Kind == kind && !book.Withdrawn(k.Kid)))
            {
                if (rings.TryGetValue(kind, out var had) && had.Kid == k.Kid) { next[kind] = had; break; }
                if (folder.Pem($"{kind}-{k.Kid}.pem") is not { } key) continue;
                if (Paper.Text(key.ExportSubjectPublicKeyInfo()) != k.Public) { key.Dispose(); wrong.Add($"{kind}-{k.Kid}.pem is another key than the one in the list"); continue; }
                next[kind] = new(k.Kid, key); break;
            }
        wrong.AddRange(Needed.Where(k => !next.ContainsKey(k)).Select(k => "no key for " + k)); Say(wrong);
        rings = next; if (book.Text != "") text = book.Text;
    }
    void Say(List<string> wrong) { var s = string.Join("; ", wrong); if (told != s && s != "") log.LogWarning("signing keys: {What}", s); told = s; }

    public string Sign(string kind, byte[] body)
    {
        var r = rings.GetValueOrDefault(kind) ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
        lock (r) return Signed.Write(kind, r.Kid, r.Key, body);
    }
}
