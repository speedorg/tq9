using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>Our form of a signed text and the list of keys (KEY-1 to 3), without a backend.</summary>
public sealed class Signs
{
    const string World = "test", Mine = "01234567-89ab-cdef-0123-456789abcdef", Other = "11234567-89ab-cdef-0123-456789abcdef";
    static ECDsa Key() => ECDsa.Create(ECCurve.NamedCurves.nistP256);
    static string Open(ECDsa k) => Paper.Text(k.ExportSubjectPublicKeyInfo());
    static byte[] U(string s) => Encoding.UTF8.GetBytes(s);
    readonly ECDsa root1 = Key(), root2 = Key(), pass = Key(), orders = Key(), old = Key(), cities = Key();
    string[] Roots => [Open(root1), Open(root2)];
    KeyRow[] Rows => [new("p1", Kinds.Pass, Open(pass)), new("o1", Kinds.Orders, Open(orders)), new("c1", Kinds.Cities, Open(cities)), new("o0", Kinds.Orders, Open(old), true)];
    string List(long number, IEnumerable<KeyRow> rows, string kid = "root1", ECDsa? by = null, string more = "") => Signed.Write(Kinds.Keys, kid, by ?? root1, U($$"""{"iss":"{{World}}",{{more}}"num":{{number}},"iat":5,"keys":{{JsonSerializer.Serialize(rows.ToArray(), JsonSerializerOptions.Web)}}}"""));
    KeyBook Book() { var b = new KeyBook(World, Roots, KeysMemory.None); Assert.Null(b.Take(List(7, Rows))); return b; }
    const string Good = $$"""{"iss":"test","aud":"{{Mine}}","num":42,"iat":5,"life":1,"after":0,"next":42,"now":5000,"orders":[{"n":42,"kind":"banned","who":"x","on":5}]}""";
    static string? Why(KeyBook b, string text) => b.Open(text, Kinds.Orders, Json.Default.OrdersBody, Mine, out var why) == null ? why : null;

    [Fact] public void EachKindItsKey()
    {
        var b = Book(); string By(string kid, ECDsa k, string body = Good, string kind = Kinds.Orders) => Signed.Write(kind, kid, k, U(body)); var good = By("o1", orders); Assert.Null(Why(b, good));
        Assert.Equal(Refusals.WrongKey, Why(b, By("p1", pass))); Assert.Equal(Refusals.WrongKey, Why(b, By("o0", old))); Assert.Equal(Refusals.WrongKey, Why(b, By("x9", orders))); Assert.Equal(Refusals.WrongKey, Why(b, By("o1", old))); Assert.Equal(Refusals.WrongKey, Why(b, By("root1", root1)));
        Assert.Equal(Refusals.OtherCity, Why(b, By("o1", orders, Good.Replace(Mine, Other)))); Assert.Equal(Refusals.WrongKey, Why(b, By("o1", old, Good.Replace(Mine, Other)))); Assert.Equal(Refusals.WrongKey, Why(b, By("o1", orders, Good.Replace("\"test\"", "\"elsewhere\""))));
        Assert.Equal(Refusals.UnknownKind, Why(b, By("o1", orders, kind: "gifts"))); Assert.Equal(Refusals.BrokenText, Why(b, By("c1", cities, kind: Kinds.Cities)));
        Assert.Null(Why(b, By("o1", orders, Good.Replace("\"num\"", "\"new\":{\"a\":[1]},\"num\""))));                                  // a field nobody knows changes nothing
    }
    [Fact] public void BrokenTexts()
    {
        var b = Book(); string By(string body) => Signed.Write(Kinds.Orders, "o1", orders, U(body)); foreach (var f in new[] { "\"life\":1,", "\"after\":0,", "\"next\":42,", "\"now\":5000,", "\"kind\":\"banned\"," }) Assert.True(Why(b, By(Good.Replace(f, ""))) == Refusals.BrokenText, f); var good = By(Good); var p = good.Split('.');
        foreach (var body in new[] { Good.Replace("\"num\":42,", ""), Good.Replace("\"num\":42", "\"num\":42,\"num\":43"), Good.Replace("\"num\":42", "\"num\":0"), Good.Replace("\"num\":42", "\"num\":4.5"), Good.Replace("\"num\":42", "\"num\":\"42\""), Good.Replace("\"iat\":5,", ""), Good.Replace("\"iss\":\"test\",", ""),
            Good.Replace($"\"aud\":\"{Mine}\",", ""), Good.Replace($"\"{Mine}\"", "7"), Good.Replace("\"on\":5", "\"on\":5,\"on\":6"), "[]", "null", "", "{" }) Assert.True(Why(b, By(body)) == Refusals.BrokenText, body);
        string Head(string h) => Paper.Text(U(h)) + "." + p[1] + "." + p[2];
        foreach (var text in new[] { null!, "", "..", By("{\"iss\":\"\\ud800\"" + Good[13..]), By(Good.Replace(Mine, "\\ud800")), By("{\"\\ud800\":1," + Good[1..]), p[0] + "." + p[1], good + ".x", p[0] + "." + p[1] + "=." + p[2], p[0] + "." + p[1] + "." + p[2][..^2], Head("""{"alg":"none","kid":"o1","typ":"orders+jwt"}"""), Head("""{"alg":"HS256","kid":"o1","typ":"orders+jwt"}"""), Head("""{"alg":"ES256","kid":"o1","kid":"o0","typ":"orders+jwt"}"""), Head("""{"alg":"ES256","typ":"orders+jwt"}""") })
            Assert.True(Why(b, text) == Refusals.BrokenText, text);
        Assert.Equal(Refusals.WrongKey, Why(b, p[0] + "." + Paper.Text(U(Good.Replace("42", "43"))) + "." + p[2])); Assert.Equal(Refusals.TooLarge, Why(b, new string('A', Signed.MaxLength + 1)));
    }
    /// <summary>KEY-2, 3: only a root makes a list; a withdrawn key stays withdrawn, over a restart too.</summary>
    [Fact] public void OnlyARootSaysWhichKeysCount()
    {
        var b = Book(); Assert.Equal(Refusals.NotNewer, b.Take(List(7, Rows))); Assert.Equal(Refusals.WrongKey, b.Take(List(8, Rows, "o1", orders))); Assert.Equal(Refusals.WrongKey, b.Take(List(8, Rows, "root1", root2))); Assert.Equal(Refusals.BrokenText, b.Take(List(8, Rows, more: $"\"aud\":\"{Mine}\",")));
        Assert.Equal(Refusals.BrokenText, b.Take(List(8, [Rows[0], Rows[0]]))); Assert.Equal(Refusals.BrokenText, b.Take(List(8, [new("root1", Kinds.Orders, Open(orders))])));
        // one key under two names, a root as a key of ours, a key that is none: and nothing of such a list counts, also not its number
        foreach (var bad in new KeyRow[] { new("o2", Kinds.Orders, Open(pass)), new("o2", Kinds.Orders, Open(root2)), new("o2", Kinds.Orders, "AAAA") }) Assert.Equal(Refusals.BrokenText, b.Take(List(8, [Rows[0] with { Withdrawn = true }, .. Rows[1..], bad]))); Assert.NotNull(b.Of(Kinds.Pass, "p1")); Assert.Equal(7, b.Number);
        // the second root counts as much, and what the new list forgets stays dead
        Assert.Null(b.Take(List(8, [.. Rows[..3], Rows[3] with { Withdrawn = false }], "root2", root2))); Assert.Null(b.Of(Kinds.Orders, "o0")); Assert.NotNull(b.Of(Kinds.Orders, "o1")); Assert.Null(b.Of(Kinds.Cities, "o1"));
        var again = new KeyBook(World, Roots, b.Memory()); Assert.Equal(8, again.Number); Assert.Null(again.Of(Kinds.Orders, "o0")); Assert.True(again.Withdrawn("o0"));
        // an older list that comes late says one thing only: what is withdrawn
        Assert.Equal(Refusals.NotNewer, again.Take(List(6, [Rows[0] with { Withdrawn = true }]))); Assert.Null(again.Of(Kinds.Pass, "p1")); Assert.NotNull(again.Of(Kinds.Orders, "o1"));
        // a file on the disk of a city that somebody has changed is not a list
        Assert.Equal(0, new KeyBook(World, Roots, b.Memory() with { Text = List(9, Rows, "root1", old) }).Number);
    }
    /// <summary>END: nobody alone can say that we are no more.</summary>
    [Fact] public void EndedNeedsTwo()
    {
        using var next = Key(); using var late = Key(); var day = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000); string Text(string kid, ECDsa k, long last = 5) => Signed.Write(Kinds.Ended, kid, k, U($$"""{"iss":"{{World}}","num":1,"iat":9,"last":{{last}}}"""));
        string List1(long n, params KeyRow[] more) => List(n, [.. Rows, .. more]); var b = Book(); Assert.Null(b.Take(List1(8, new KeyRow("n1", Kinds.Ended, Open(next))))); Ending Fresh1() => new(b, EndedMemory.None);
        var e = Fresh1(); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(Text("root1", root1), day)); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(Text("root1", root1), day.AddYears(5))); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(Text("root2", root2, 6), day)); Assert.Null(e.Said);
        // the second half may come years and a restart later
        e = new(b, System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(e.Memory(), Json.Default.EndedMemory), Json.Default.EndedMemory)!); Assert.Null(e.Take(Text("root1", root1, 6), day)); Assert.Equal(6, e.Said!.Last); Assert.Equal(6, new Ending(b, e.Memory()).Said!.Last); Assert.Equal(2, e.Memory().Texts.Length);
        // a successor whom our list named while we were heard, and one root, after 90 days of silence
        e = Fresh1(); Assert.Equal(Refusals.WrongKey, e.Take(Text("n1", next), day)); e.Heard(day, day); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(Text("n1", next), day)); Assert.Equal(Refusals.NotYet, e.Take(Text("root2", root2), day.AddDays(89.9))); Assert.Null(e.Take(Text("root2", root2), day.AddDays(90)));
        // one whom only a list from the silence names is nobody: who has stolen one root cannot name himself
        e = Fresh1(); e.Heard(day, day); Assert.Null(b.Take(List1(9, new KeyRow("n1", Kinds.Ended, Open(next)), new KeyRow("n2", Kinds.Ended, Open(late))))); Assert.Equal(Refusals.WrongKey, e.Take(Text("n2", late), day.AddDays(100))); e.Take(Text("n1", next), day); Assert.Null(b.Take(List1(10, new KeyRow("n1", Kinds.Ended, Open(next), true)))); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(Text("root1", root1), day.AddDays(100)));
        // nor can he put his own key under the name that is there, nor drop the name; and nobody has to bring the two words again when the time is over
        b = Book(); Assert.Null(b.Take(List1(8, new KeyRow("n1", Kinds.Ended, Open(next))))); e = Fresh1(); e.Heard(day, day); Assert.Null(b.Take(List1(9, new KeyRow("n1", Kinds.Ended, Open(late))))); Assert.Equal(Refusals.WrongKey, e.Take(Text("n1", late), day.AddDays(100)));
        Assert.Null(b.Take(List1(10))); Assert.Equal(Refusals.TwoKeysNeeded, e.Take(Text("n1", next), day)); Assert.Equal(Refusals.NotYet, e.Take(Text("root1", root1), day.AddDays(1))); Assert.False(e.Look(day.AddDays(89))); Assert.True(e.Look(day.AddDays(91)));
        // an answer of before the silence that somebody kept and brings now; and a clock that was a year ahead all the time
        Assert.Null(b.Take(List1(11, new KeyRow("n2", Kinds.Ended, Open(late))))); e = Fresh1(); e.Heard(day, day); Assert.Null(b.Take(List1(12, new KeyRow("n3", Kinds.Ended, Open(next))))); e.Heard(day.AddDays(-1), day.AddDays(1)); Assert.Equal(Refusals.WrongKey, e.Take(Text("n3", next), day.AddDays(100)));
        e = Fresh1(); e.Heard(day, day.AddYears(1)); e.Take(Text("n3", next), day.AddYears(1)); Assert.Equal(Refusals.NotYet, e.Take(Text("root1", root1), day.AddYears(1).AddDays(80))); Assert.True(e.Look(day.AddYears(1).AddDays(91)));
        e = Fresh1(); for (var i = 0; i < 9; i++) e.Take(Text("root1", root1), day); Assert.Single(e.Memory().Texts);
        e = Fresh1(); for (var i = 10; i < 30; i++) e.Take(Text("root1", root1, i), day); Assert.Equal(4, e.Memory().Texts.Length);
        foreach (var (kid, k) in new[] { ("p1", pass), ("o1", orders) }) Assert.Equal(Refusals.WrongKey, e.Take(Text(kid, k), day)); Assert.Equal(Refusals.BrokenText, e.Take(Signed.Write(Kinds.Ended, "root1", root1, U($$"""{"iss":"{{World}}","num":1,"iat":9}""")), day));
    }
    sealed record Theirs(Order[] Orders);                        // they write no life, after, next and now yet
    /// <summary>The same examples as whoever built the other side: ONLINE_VECTORS is the folders with them, with a semicolon between.</summary>
    [Fact] public void ExamplesOfTheOtherSide()
    {
        if (Environment.GetEnvironmentVariable("ONLINE_VECTORS") is not { Length: > 0 } folder) return;
        JsonElement[] Read(string f) => [.. folder.Split(';').Select(d => Path.Combine(d, f)).Where(File.Exists).SelectMany(File.ReadLines).Where(l => l != "").Select(l => JsonDocument.Parse(l).RootElement)]; static string S(JsonElement e, string n) => e.GetProperty(n).GetString()!;
        var keys = Read("keys.jsonl").ToDictionary(k => S(k, "name"), k => S(k, "open")); var texts = Read("signed-texts.jsonl"); var world = JsonDocument.Parse(Paper.Bytes(S(texts[0], "text").Split('.')[1])!).RootElement.GetProperty("iss").GetString()!;
        var b = new KeyBook(world, [keys["root1"], keys["root2"]], KeysMemory.None); var (seen, left) = (0, 0); Assert.Null(b.Take(S(texts[0], "text"))); b = new(world, [keys["root1"], keys["root2"]], KeysMemory.None);
        foreach (var t in texts)
        {
            var text = S(t, "text"); var typ = ""; try { typ = JsonDocument.Parse(Paper.Bytes(text.Split('.')[0])!).RootElement.GetProperty("typ").GetString()!; } catch (Exception e) when (e is JsonException or ArgumentNullException) { }
            if (typ is "deletion+jwt") { left++; continue; }                                                                // kinds we do not have yet
            string? said; if (t.GetProperty("take").GetBoolean()) said = b.Take(text);
            else if (typ == "keys+jwt") { var other = new KeyBook(world, [keys["root1"], keys["root2"]], KeysMemory.None); said = other.Take(text); }
            else if (typ == "cities+jwt") said = b.Open(text, Kinds.Cities, Json.Default.CitiesBody, null, out var w1) == null ? w1 : null;
            else if (typ == "seatpass+jwt") said = b.Open(text, Kinds.Seat, Json.Default.SeatBody, Mine, out var w3) == null ? w3 : null;
            else said = b.Open(text, Kinds.Orders, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<Theirs>)JsonSerializerOptions.Web.GetTypeInfo(typeof(Theirs)), Mine, out var w2) is { } o ? o.Orders.Any(i => i.Until <= 0) ? Refusals.BrokenText : null : w2;
            Assert.True((said ?? "fine") == S(t, "answer"), $"{S(t, "case")}: we say {said ?? "fine"}, they {S(t, "answer")}"); seen++;
        }
        foreach (var t in Read("proofs.jsonl").Where(t => t.TryGetProperty("open_key", out _)))
        {
            using var k = Paper.PublicKey(S(t, "open_key")); var sig = Paper.Bytes(S(t, "proof")); var good = k != null && sig != null && k.VerifyData(Paper.Proof(Guid.Parse(S(t, "community")).ToString(), S(t, "fresh"), S(t, "city_key")), sig, HashAlgorithmName.SHA256);
            Assert.True(good == (S(t, "answer") == "fine"), S(t, "case")); seen++;
        }
        Assert.True(seen > 40, $"{seen}"); Console.WriteLine($"EXAMPLES: {seen} the same, {left} of kinds we do not have yet");
    }
}
