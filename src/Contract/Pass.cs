using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Online.Contract
{
    // The pass is a JWS in compact form (RFC 7515), ES256 only. Written here because the game server must check it offline without a
    // package; tests/PassTests compares it with Microsoft's library.
    public sealed record PassHead(string Alg, string Kid, string Typ);
    public sealed record PassBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("aud")] string Community, [property: JsonPropertyName("sub")] string Person,
        [property: JsonPropertyName("nbf")] long From, [property: JsonPropertyName("exp")] long Until, [property: JsonPropertyName("jti")] string Id,
        [property: JsonPropertyName("life")] long Life, [property: JsonPropertyName("pk")] string PlayerKey);

    public static class Paper
    {
        public const string Method = "ES256", Kind = "pass+jwt";
        public const int MaxLength = 2048;

        public static string Text(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        public static byte[]? Bytes(string s)
        {
            var t = s.Replace('-', '+').Replace('_', '/');
            try
            {
                var b = Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
                return Text(b) == s ? b : null;                      // one spelling only
            }
            catch (FormatException) { return null; }
        }

        public static string Write(PassBody body, string kid, ECDsa key) => Signed.Write(Kinds.Pass, kid, key, JsonSerializer.SerializeToUtf8Bytes(body, Json.Default.PassBody));

        /// <summary>null = not from us. The method is fixed here and never taken from the paper; the head only names the key.</summary>
        public static PassBody? Read(string pass, Func<string, ECDsa?> keyOf, out string refusal)
        {
            refusal = Refusals.PassBad;
            var p = pass == null || pass.Length > MaxLength ? Array.Empty<string>() : pass.Split('.');
            if (p.Length != 3) return null;
            byte[]? h = Bytes(p[0]), b = Bytes(p[1]), s = Bytes(p[2]);
            if (h == null || b == null || s == null || s.Length != 64) return null;
            try
            {
                if (!Signed.Once(h) || !Signed.Once(b)) return null;
                var head = JsonSerializer.Deserialize(h, Json.Default.PassHead);
                if (head == null || head.Alg != Method || head.Typ != Kind || head.Kid == null) return null;
                var key = keyOf(head.Kid);
                if (key == null) { refusal = Refusals.PassKeyUnknown; return null; }
                if (!key.VerifyData(Encoding.ASCII.GetBytes(p[0] + "." + p[1]), s, HashAlgorithmName.SHA256)) return null;
                return JsonSerializer.Deserialize(b, Json.Default.PassBody);
            }
            catch (Exception e) when (e is JsonException || e is InvalidOperationException) { return null; }
        }

        /// <summary>What a player signs to show that the key in the pass is his. In it is the key of the city he sees: whoever stands in between cannot use it with the real city (PASS-4). It must be the key the encrypted line was opened with, never one that somebody only names: the open key of a city is known to all.</summary>
        public static byte[] Proof(string community, string challenge, string cityKey) => Encoding.UTF8.GetBytes("join\n" + community + "\n" + challenge + "\n" + cityKey);

        public static ECDsa? PublicKey(string text)
        {
            var b = Bytes(text);
            if (b == null || b.Length != 91) return null;             // a P-256 key in its usual envelope has exactly this length
            var k = ECDsa.Create();
            try
            {
                k.ImportSubjectPublicKeyInfo(b, out var n);
                if (n == b.Length && k.KeySize == 256 && k.ExportParameters(false).Curve.Oid.Value == "1.2.840.10045.3.1.7") return k;
            }
            catch (CryptographicException) { }
            k.Dispose(); return null;
        }
    }
}
