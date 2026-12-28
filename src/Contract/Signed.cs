using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Online.Contract
{
    // Everything we sign has one form (KEY-1): head.body.signature as a JWS, ES256 only, and each kind has keys of its own. The pass is in Pass.cs; it is older and has no number.

    public static class Kinds { public const string Pass = "pass", Keys = "keys", Orders = "orders", Cities = "cities", Deletion = "deletion", Seat = "seatpass", Ended = "ended", Bulk = "bulk", Looks = "statement"; }

    /// <param name="Kind">The only kind this key may sign.</param>
    public sealed record KeyRow(string Kid, string Kind, string Public, bool Withdrawn = false);
    public sealed record KeysBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At, [property: JsonRequired] KeyRow[] Keys);

    /// <param name="Until">Seconds since 1970; left out = for good.</param>
    /// <param name="Deletion">The number of the deletion, for locked, deletion-cancelled and gone. An order about another number leaves this one alone.</param>
    /// <param name="Who">The person it is about; left out in an order about none.</param>
    /// <param name="What">Which file or program, for an order about one.</param>
    /// <param name="Text">The second signature of an order to all cities, kind bulk. Without it such an order counts nothing (BULK-1).</param>
    /// <param name="Taken">For looks-changed: statements about this person with a lower one count no more (OUT-5).</param>
    public sealed record Order([property: JsonRequired] long N, [property: JsonRequired] string Kind, string? Who, long On, long? Until = null, long? Deletion = null, string? What = null, string? Text = null, long? Taken = null);
    /// <summary>An order to all cities at once, signed with a key that is on none of our machines.</summary>
    /// <param name="What">A file: its SHA-256, 64 small hex signs. A program: its version, at most 40 letters.</param>
    /// <param name="From">In seconds. It does not count before: time to notice that somebody has stolen a key, and to withdraw it.</param>
    public sealed record BulkBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At, [property: JsonRequired] string Kind, [property: JsonRequired] string What, [property: JsonRequired] long From)
    {
        public bool Fits() => From >= At && From < 253402300799 && What != null && (Kind == NewsKinds.FileBack ? What.Length == 64 && What.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f') : Kind == NewsKinds.Build && What.Length > 0 && What.Length <= 40 && !What.Any(char.IsControl));
    }
    /// <summary>Our last word on one deletion for one community.</summary>
    /// <param name="What">gone or deletion-cancelled.</param>
    public sealed record DeletionBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("aud")] string Community, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At,
        [property: JsonRequired] long Deletion, [property: JsonRequired] string Who, [property: JsonRequired] string What, long On);
    /// <summary>The paper of a second player at one PC: for this PC, this key and this life of the city, and for one coming-in. It never changes the key of a card (SEAT-3).</summary>
    /// <param name="Number">Rises for the person. Its upper half is our life, as for the news.</param>
    public sealed record SeatBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("aud")] string Community, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At,
        [property: JsonPropertyName("exp"), JsonRequired] long Until, [property: JsonRequired] string Who, [property: JsonPropertyName("pk"), JsonRequired] string PlayerKey, [property: JsonRequired] string Pc, [property: JsonRequired] string Life);
    /// <summary>What a person may wear and use in one community: brought by his own PC, true without us for 30 days (LOOKS).</summary>
    /// <param name="Number">Rises with our time, taken before we looked; for each city and person it starts somewhere else. A lower one than the city has is older.</param>
    /// <param name="Until">In seconds. Later the city wants a fresh one; whether it takes the old one while none can be had, the city decides.</param>
    /// <param name="Taken">Rises only when something was taken back; read together with what stands here. The news looks-changed says from which one on a statement counts.</param>
    public sealed record LooksBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("aud")] string Community, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At,
        [property: JsonPropertyName("exp"), JsonRequired] long Until, [property: JsonRequired] string Who, [property: JsonRequired] LooksRow[] May, long Taken = 0);
    /// <param name="Id">A random name of this row for this community alone. It ends when what it stands for was taken back; the same thing got again has another one.</param>
    /// <param name="Until">In seconds; left out = as long as a statement holds it.</param>
    public sealed record LooksRow([property: JsonRequired] string Id, [property: JsonRequired] string What, long? Until = null);
    /// <param name="After">What was asked: these are all orders after that number, up to Next. Numbers have holes after a restore of ours, so not the numbers but this says that nothing is missing.</param>
    /// <param name="Now">Our time in milliseconds.</param>
    /// <param name="Ask">The random word of the question. Only so the city knows that this is no answer of yesterday.</param>
    public sealed record OrdersBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("aud")] string Community, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At,
        [property: JsonRequired] long Life, [property: JsonRequired] long After, [property: JsonRequired] long Next, [property: JsonRequired] long Now, [property: JsonRequired] Order[] Orders, string? Ask = null);

    /// <param name="Key">The open key of the city: who answers under another one is not this city.</param>
    /// <param name="Addresses">Each with its kind in front, as ip:203.0.113.7:7777. A kind a program does not know it leaves alone.</param>
    public sealed record CityRow(string Community, string Name, string Key, string[] Addresses, int Players, int Places, string Version, string? Set = null, int Network = 0, int Labels = 0, string? By = null, long? Until = null, int State = CityStates.Open);
    public sealed record CitiesBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At, [property: JsonRequired] CityRow[] Cities);

    /// <summary>What a program keeps on its disk about our keys.</summary>
    /// <param name="Withdrawn">No name ever leaves this list.</param>
    public sealed record KeysMemory(string Text, string[] Withdrawn) { public static KeysMemory None => new KeysMemory("", Array.Empty<string>()); }

    /// <summary>Which keys count. Only a list signed by one of the roots says so, and the roots stand in the program (KEY-2, 3).</summary>
    public sealed class KeyBook
    {
        readonly string world;
        readonly Dictionary<string, string> roots = new Dictionary<string, string>();
        readonly HashSet<string> withdrawn;
        Dictionary<string, KeyRow> rows = new Dictionary<string, KeyRow>();
        public string Text { get; private set; } = "";
        /// <summary>Rises with each new list and each key that we hear is withdrawn: what was checked before is checked again.</summary>
        public int Changes { get; private set; }
        public long Number { get; private set; }
        public KeyRow[] Rows { get; private set; } = Array.Empty<KeyRow>();

        /// <param name="roots">Two open keys, the first is root1, the second root2.</param>
        public KeyBook(string world, IReadOnlyList<string> roots, KeysMemory memory)
        {
            this.world = world; withdrawn = new HashSet<string>(memory.Withdrawn);
            for (var i = 0; i < roots.Count; i++) this.roots["root" + (i + 1)] = roots[i];
            if (memory.Text != "") Take(memory.Text);
        }
        public KeysMemory Memory() => new KeysMemory(Text, withdrawn.ToArray());

        /// <summary>null = taken over. A withdrawn key stays withdrawn, also if a later list leaves it out, and an older list that knows more of them is heard about that alone.</summary>
        public string? Take(string text)
        {
            var body = Signed.Open(text, Kinds.Keys, Json.Default.KeysBody, world, null, kid => roots.TryGetValue(kid, out var r) ? r : null, out var why);
            if (body == null) return why;
            if (body.Keys == null || body.Keys.Any(k => k?.Kid == null || k.Kind == null || k.Public == null) || body.Keys.Select(k => k.Kid).Distinct().Count() != body.Keys.Length || body.Keys.Any(k => roots.ContainsKey(k.Kid) || roots.ContainsValue(k.Public) || !IsKey(k.Public)) || body.Keys.Select(k => k.Public).Distinct().Count() != body.Keys.Length) return Refusals.BrokenText;
            foreach (var k in body.Keys.Where(k => k.Withdrawn)) Gone(k.Kid);
            if (body.Number <= Number) return Refusals.NotNewer;
            Changes++; Text = text; Number = body.Number; Rows = body.Keys; rows = body.Keys.ToDictionary(k => k.Kid); return null;
        }
        void Gone(string kid) { if (withdrawn.Add(kid)) Changes++; }
        static bool IsKey(string open) { using var k = Paper.PublicKey(open); return k != null; }
        /// <summary>What another copy of the same program knows: only ever more.</summary>
        public void Learn(KeysMemory other) { foreach (var k in other.Withdrawn) Gone(k); if (other.Text != "") Take(other.Text); }
        public bool Withdrawn(string kid) => withdrawn.Contains(kid);
        /// <summary>null = no key of this name may sign this kind.</summary>
        public string? Of(string kind, string kid) => !withdrawn.Contains(kid) && rows.TryGetValue(kid, out var k) && k.Kind == kind ? k.Public : null;
        /// <summary>The open key of a root, or null.</summary>
        internal string? Root(string kid) => roots.TryGetValue(kid, out var r) ? r : null;
        internal string World => world;
        /// <summary>The keys that may say with one root that we have ended: who takes over from us.</summary>
        internal KeyRow[] Successors() => Rows.Where(k => k.Kind == Kinds.Ended && !withdrawn.Contains(k.Kid)).ToArray();
        /// <param name="named">Hears which key the text names.</param>
        public T? Open<T>(string text, string kind, JsonTypeInfo<T> form, string? community, out string why, Action<string>? named = null) where T : class => Signed.Open(text, kind, form, world, community, kid => { named?.Invoke(kid); return Of(kind, kid); }, out why);
    }

    public static class Signed
    {
        public const int MaxLength = 1_400_000;
        static readonly string[] All = { Kinds.Keys, Kinds.Orders, Kinds.Cities, Kinds.Deletion, Kinds.Seat, Kinds.Ended, Kinds.Bulk, Kinds.Looks };

        /// <summary>The text for a body that is JSON already.</summary>
        public static string Write(string kind, string kid, ECDsa key, byte[] body)
        {
            var open = Paper.Text(JsonSerializer.SerializeToUtf8Bytes(new PassHead(Paper.Method, kid, kind + "+jwt"), Json.Default.PassHead)) + "." + Paper.Text(body);
            return open + "." + Paper.Text(key.SignData(Encoding.ASCII.GetBytes(open), HashAlgorithmName.SHA256));
        }

        /// <summary>Checked in this order, and the first that fits is said: size, form, kind, what the kind must hold, key and signature, receiver. Whether it is newer asks whoever keeps it.</summary>
        /// <param name="community">Whose text this must be; null for a kind that is for everybody.</param>
        /// <param name="keyOf">The open key with this name, if it may sign this kind.</param>
        public static T? Open<T>(string text, string kind, JsonTypeInfo<T> form, string world, string? community, Func<string, string?> keyOf, out string why) where T : class
        {
            why = Refusals.TooLarge; if (text?.Length > (kind == Kinds.Seat ? Paper.MaxLength : MaxLength)) return null;
            why = Refusals.BrokenText; var p = (text ?? "").Split('.'); if (p.Length != 3) return null;
            byte[]? h = Paper.Bytes(p[0]), b = Paper.Bytes(p[1]), s = Paper.Bytes(p[2]); if (h == null || b == null || s == null || s.Length != 64) return null;
            try
            {
                if (!Once(h) || !Once(b)) return null;
                var head = JsonSerializer.Deserialize(h, Json.Default.PassHead); if (head?.Kid == null || head.Typ == null || head.Alg != Paper.Method) return null;
                using var all = JsonDocument.Parse(b); var r = all.RootElement; if (!Whole(r, "num")) return null;
                if (head.Typ != kind + "+jwt") { if (!All.Any(k => head.Typ == k + "+jwt")) why = Refusals.UnknownKind; return null; }
                var aud = r.TryGetProperty("aud", out var a) ? a.ValueKind == JsonValueKind.String ? a.GetString() : "" : null;
                if (!Whole(r, "iat") || !r.TryGetProperty("iss", out var iss) || iss.ValueKind != JsonValueKind.String || (community == null) != (aud == null)) return null;
                var body = JsonSerializer.Deserialize(b, form); if (body == null) return null;
                why = Refusals.WrongKey;
                using var key = keyOf(head.Kid) is { } open ? Paper.PublicKey(open) : null;
                if (key == null || !key.VerifyData(Encoding.ASCII.GetBytes(p[0] + "." + p[1]), s, HashAlgorithmName.SHA256) || iss.GetString() != world) return null;
                why = Refusals.OtherCity; return aud == community ? body : null;
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException) { return null; }     // the second: letters that are none
        }
        /// <summary>The name of the key, of a text that was opened.</summary>
        internal static string KeyName(string text) => JsonSerializer.Deserialize(Paper.Bytes(text.Split('.')[0])!, Json.Default.PassHead)!.Kid;
        static bool Whole(JsonElement e, string name) => e.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt64(out var v) && v > 0;
        /// <summary>One object, and no name in it twice, at any depth: two readers could take a different one of the two.</summary>
        internal static bool Once(byte[] json)
        {
            var r = new Utf8JsonReader(json); var names = new Stack<HashSet<string>>(); var first = true;
            while (r.Read())
            {
                if (first && r.TokenType != JsonTokenType.StartObject) return false; first = false;
                if (r.TokenType == JsonTokenType.StartObject) names.Push(new HashSet<string>());
                else if (r.TokenType == JsonTokenType.EndObject) names.Pop();
                else if (r.TokenType == JsonTokenType.PropertyName && !names.Peek().Add(r.GetString()!)) return false;
            }
            return !first;
        }
    }
}
