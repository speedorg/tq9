using System.Security.Cryptography;
using System.Text.Json;
using Online.Contract;
using Online.Shell;

namespace Online.Door;

/// <summary>Our signing keys (KEY-2 to 4). The list of them is a text that a root has signed somewhere else and that a person puts into the folder of the keys, as keys.jws. This program never sees a root.</summary>
public sealed class Signers(KeyFolder folder, DoorSettings set, ILogger<Signers> log)
{
    public const string File = "keys.jws", EndFile = "ended.jws";
    const string Seen = "keys-seen.json";                            // the newest list and every withdrawn name we ever took: a start with an older file must not bring one back
    static readonly string[] Needed = [Kinds.Pass, Kinds.Orders, Kinds.Cities, Kinds.Deletion, Kinds.Seat, Kinds.Looks];
    sealed record Ring(string Kid, string Public, ECDsa Key);
    /// <summary>The list and the keys that go with it, always changed together.</summary>
    sealed record Now(string Text, Dictionary<string, Ring> Rings, KeyRow[] Good);
    readonly KeyBook book = new(set.World, set.RootKeys, KeysMemory.None);
    volatile Now? now; string? told; int unsaved;

    /// <summary>The signed list. Not read yet is not "there are none".</summary>
    public string Keys => now?.Text ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    /// <summary>The word that we are no more, if it lies in the folder signed by both roots, one text in each line (END-1): the texts that say the same, and the time they name. Whoever tells it compares that first.</summary>
    public EndWord? Word => word;
    /// <summary>Was the folder read the last time we looked? Until then "no word" is not known.</summary>
    public bool Looked => looked;
    public sealed record EndWord(string[] Texts, DateTimeOffset Last);
    volatile EndWord? word; volatile bool looked;
    /// <summary>The same, as soon as it may be told.</summary>
    public string[]? Told { get; set; }
    void End(List<string> wrong)
    {
        EndWord? found = null; var read = false;
        try
        {
            // a file that is not there and one that cannot be reached look the same to Exists: opening it tells them apart
            string[] lines; try { lines = System.IO.File.ReadAllLines(Path.Combine(folder.Folder, EndFile)); } catch (FileNotFoundException) { word = null; looked = true; return; }
            // the last pair counts: a right one may have been written below a wrong one
            var e = new Ending(book, EndedMemory.None); foreach (var x in lines.Reverse()) e.Take(x.Trim(), DateTimeOffset.MinValue);
            if (e.Said is { } said) found = new(e.Memory().Texts, DateTimeOffset.FromUnixTimeSeconds(said.Last)); else wrong.Add(EndFile + " is not signed by both roots");
            read = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { wrong.Add($"{EndFile} cannot be read: {e.Message}"); }
        word = found; looked = read;       // in this order: whoever sees "looked" sees the word too
    }
    /// <summary>The open half of a key of ours that counts, for a text that comes back to us.</summary>
    public string? Open(string kind, string kid) => (now ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 }).Good.FirstOrDefault(k => k.Kind == kind && k.Kid == kid)?.Public;
    public bool Ready => now is { } n && Needed.All(n.Rings.ContainsKey);
    public bool Can(string kind) => now is { } n && n.Rings.ContainsKey(kind);

    /// <summary>Every few seconds, one caller: a new list, and for each kind the first key of it that is not withdrawn and whose other half lies here.</summary>
    public void Load()
    {
        var wrong = new List<string>(); string path = Path.Combine(folder.Folder, File), seen = Path.Combine(folder.Folder, Seen); 
        if (Learn(seen, wrong))
        {
            try
            {
                if (!System.IO.File.Exists(path)) wrong.Add(File + " is missing");
                else if (System.IO.File.ReadAllText(path).Trim() is var text && text != book.Text && book.Take(text) is { } no) wrong.Add($"{File} is not taken: {no}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { wrong.Add($"{File} cannot be read: {e.Message}"); }      // what another copy has learned counts all the same
            try { if (book.Text != "") Save(seen); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { if (++unsaved == 3) log.LogWarning("signing keys: {What} cannot be written: {Why}", Seen, e.Message); }
        }
        // a withdrawn key is out at once, also when the disk is full
        var rings = new Dictionary<string, Ring>();
        foreach (var kind in Needed)
        {
            foreach (var k in book.Rows.Where(k => k.Kind == kind && !book.Withdrawn(k.Kid)))
                if (Find(k, wrong) is { } ring) { rings[kind] = ring; break; }
            if (!rings.ContainsKey(kind)) wrong.Add("no key for " + kind);
        }
        if (book.Text != "") now = new(book.Text, rings, [.. book.Rows.Where(k => !book.Withdrawn(k.Kid))]); End(wrong);
        var said = string.Join("; ", wrong); if (told != said && said != "") log.LogWarning("signing keys: {What}", said); told = said;
    }
    /// <summary>What the last start or another copy knew. The first line is the sum of the rest. False = it is there and damaged, and we have nothing better: which keys are dead we do not know, and only a person may say "none".</summary>
    bool Learn(string seen, List<string> wrong, bool saving = false)
    {
        try
        {
            if (!System.IO.File.Exists(seen)) return true;
            // a list by a root that was replaced since is no longer taken, but its dead keys stay dead
            if (System.IO.File.ReadAllText(seen).Split('\n') is [var sum, var rest] && sum == Sum(rest) && JsonSerializer.Deserialize(rest, Json.Default.KeysMemory) is { Text: not null, Withdrawn: not null } m && m.Withdrawn.All(k => k != null)) { book.Learn(m); return true; }
            wrong.Add($"{Seen} is broken: put it back from a copy, or delete it if no key was ever withdrawn");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { wrong.Add($"{Seen} cannot be read: {e.Message}"); if (saving) throw; }
        return book.Text != "";
    }
    static string Sum(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    /// <summary>All copies may share the folder: one writes at a time, and first reads again what another one has learned meanwhile.</summary>
    void Save(string seen)
    {
        byte[] Mine() { var m = book.Memory(); Array.Sort(m.Withdrawn, StringComparer.Ordinal); var rest = JsonSerializer.Serialize(m, Json.Default.KeysMemory); return System.Text.Encoding.UTF8.GetBytes(Sum(rest) + "\n" + rest); }
        if (System.IO.File.Exists(seen) && System.IO.File.ReadAllBytes(seen).AsSpan().SequenceEqual(Mine())) { unsaved = 0; return; }
        using var alone = new FileStream(seen + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Learn(seen, [], saving: true);                             // cannot be read just now: nor is it written over, for another copy may have learned more
        using (var f = System.IO.File.Create(seen + ".new")) { f.Write(Mine()); f.Flush(true); }
        System.IO.File.Move(seen + ".new", seen, true); unsaved = 0;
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
