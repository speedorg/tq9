using System;
using System.Linq;
using System.Text.Json.Serialization;

namespace Online.Contract
{
    /// <summary>We are no more. Nothing else says so: silence is only silence (END-1).</summary>
    /// <param name="Last">When the last permission was given, in seconds. Whoever has travellers waits two hours from when it hears this.</param>
    public sealed record EndedBody(
        [property: JsonPropertyName("iss")] string World, [property: JsonPropertyName("num")] long Number, [property: JsonPropertyName("iat")] long At, [property: JsonRequired] long Last);

    /// <summary>What a program keeps on its disk about our end.</summary>
    /// <param name="Heard">The last working answer of ours.</param>
    /// <param name="Successors">The names of the keys for this word that our list held at that time: a list that came only in the silence names nobody.</param>
    /// <param name="Texts">Good texts that lack a second one.</param>
    public sealed record EndedMemory(bool Ended, DateTimeOffset? Heard, string[] Successors, string[] Texts) { public static EndedMemory None => new EndedMemory(false, null, Array.Empty<string>(), Array.Empty<string>()); }

    /// <summary>Has the service ended? For a city and for a player's program. Two keys must say the same: both roots; or one root and a successor, 90 days after we were last heard (END-2, 3).</summary>
    public sealed class Ending
    {
        public static readonly TimeSpan Silence = TimeSpan.FromDays(90);
        const int Most = 8;
        readonly KeyBook keys;
        EndedMemory m;
        public Ending(KeyBook keys, EndedMemory memory) { this.keys = keys; m = memory; }
        public bool Ended => m.Ended;
        public EndedMemory Memory() => m;

        /// <summary>At each working answer of ours, whatever it says.</summary>
        public void Heard(DateTimeOffset now) { if (m.Heard is { } h && h > now) now = h; m = m with { Heard = now, Successors = keys.Successors().ToArray() }; }

        /// <summary>A signed word, from whoever brings it. null = we have ended, for good.</summary>
        public string? Take(string text, DateTimeOffset now)
        {
            if (m.Ended) return null;
            if (Open(text, out var why) == null) return why;
            var body = text.Split('.')[1]; var by = Signed.KeyName(text);
            // of each key the newest word; a few, so that nobody fills the disk with them
            var texts = m.Texts.Where(t => Signed.KeyName(t) != by).Append(text).ToArray(); m = m with { Texts = texts.Skip(Math.Max(0, texts.Length - Most)).ToArray() };
            // looked at once more: a key may have been withdrawn since
            var same = m.Texts.Where(t => t.Split('.')[1] == body && Open(t, out _) != null).Select(Signed.KeyName).ToArray(); var roots = same.Count(k => keys.Root(k) != null);
            if (roots < 2 && (roots == 0 || same.Length < 2)) return Refusals.TwoKeysNeeded;
            if (roots < 2 && !(m.Heard is { } heard && now >= heard + Silence)) return Refusals.NotYet;
            m = m with { Ended = true }; return null;
        }
        EndedBody? Open(string text, out string why) =>
            Signed.Open(text, Kinds.Ended, Json.Default.EndedBody, keys.World, null, kid => keys.Root(kid) ?? (m.Successors.Contains(kid) ? keys.Of(Kinds.Ended, kid) : null), out why);
    }
}
