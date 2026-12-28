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
    /// <param name="Said">The word that counted: we have ended.</param>
    /// <param name="Heard">The time in the last working answer of ours; Here: what the clock here said then.</param>
    /// <param name="Successors">The keys for this word that our list held at that time, name and key: a list that came only in the silence names nobody and changes no key.</param>
    /// <param name="Texts">Good texts, also those that lack a second one.</param>
    public sealed record EndedMemory(EndedBody? Said, DateTimeOffset? Heard, DateTimeOffset Here, KeyRow[] Successors, string[] Texts) { public static EndedMemory None => new EndedMemory(null, null, DateTimeOffset.MinValue, Array.Empty<KeyRow>(), Array.Empty<string>()); }

    /// <summary>Has the service ended? For a city and for a player's program. Two keys must say the same: both roots; or one root and a successor, 90 days after we were last heard (END-2, 3).</summary>
    public sealed class Ending
    {
        public static readonly TimeSpan Silence = TimeSpan.FromDays(90);
        const int MostOfOne = 4;
        readonly KeyBook keys;
        EndedMemory m;
        public Ending(KeyBook keys, EndedMemory memory) { this.keys = keys; m = memory; }
        /// <summary>The word that counted, or null: we have not ended.</summary>
        public EndedBody? Said => m.Said;
        public EndedMemory Memory() => m;

        /// <summary>At each working answer of ours, whatever it says. An old one that arrives late changes nothing: the list of keys may have changed in the silence.</summary>
        /// <param name="ours">The time in that answer.</param>
        /// <param name="now">The clock here, as for the others. It may be wrong by years: the 90 days are counted from the later of the two.</param>
        public void Heard(DateTimeOffset ours, DateTimeOffset now) { if (m.Heard is { } h && ours <= h) return; m = m with { Heard = ours, Here = now, Successors = keys.Successors() }; }

        /// <summary>A signed word, from whoever brings it. null = we have ended, for good.</summary>
        public string? Take(string text, DateTimeOffset now)
        {
            if (m.Said != null) return null;
            if (Open(text, out var why) == null) return why;
            // what no longer counts goes: it would stand in the way of a new text under the same name. And a few of each key, so that nobody who has one fills the disk
            m = m with { Texts = m.Texts.Where(t => Open(t, out _) != null).ToArray() };
            if (!m.Texts.Any(t => Body(t) == Body(text) && Signed.KeyName(t) == Signed.KeyName(text))) { var by = Signed.KeyName(text); var his = m.Texts.Where(t => Signed.KeyName(t) == by).ToArray(); m = m with { Texts = m.Texts.Where(t => his.Length < MostOfOne || t != his[0]).Append(text).ToArray() }; }
            return Judge(Body(text), now);
        }
        /// <summary>Once a day, and when the program starts: two words that came too early may count by now.</summary>
        public bool Look(DateTimeOffset now) { foreach (var b in m.Texts.Select(Body).Distinct().ToArray()) if (m.Said == null) Judge(b, now); return m.Said != null; }

        string? Judge(string body, DateTimeOffset now)
        {
            // each is looked at once more: its key may have been withdrawn since
            var same = m.Texts.Where(t => Body(t) == body && Open(t, out _) != null).ToArray(); var by = same.Select(Signed.KeyName).Distinct().ToArray(); var roots = by.Count(k => keys.Root(k) != null);
            if (roots < 2 && (roots == 0 || by.Length < 2)) return Refusals.TwoKeysNeeded;
            if (roots < 2 && !(m.Heard is { } heard && now >= (m.Here > heard ? m.Here : heard) + Silence)) return Refusals.NotYet;
            m = m with { Said = Open(same[0], out _), Texts = same }; return null;
        }
        static string Body(string text) => text.Split('.')[1];
        EndedBody? Open(string text, out string why) =>
            Signed.Open(text, Kinds.Ended, Json.Default.EndedBody, keys.World, null, kid => keys.Root(kid) ?? (keys.Withdrawn(kid) ? null : m.Successors.FirstOrDefault(k => k.Kid == kid)?.Public), out why);
    }
}
