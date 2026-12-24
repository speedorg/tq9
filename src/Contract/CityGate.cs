using System.Diagnostics;
using System.Security.Cryptography;

namespace Online.Contract
{
    /// <summary>What a city keeps on its disk about us, so that it can go on alone after a restart.</summary>
    public sealed record GateMemory(string World, string Community, string After, long Life, DateTimeOffset Floor, KeysMemory Keys,
        Dictionary<string, DateTimeOffset?> Banned, List<string> Gone, DateTimeOffset Heard = default);

    /// <summary>The door of a city: decides without a network who comes in (PASS-2 to 10). One thread at a time.</summary>
    public sealed class CityGate
    {
        static readonly TimeSpan Slack = TimeSpan.FromMinutes(5), ChallengeLife = TimeSpan.FromMinutes(1);
        const int MostOpenChallenges = 1000;
        readonly TimeProvider pc;
        readonly Dictionary<string, DateTimeOffset> open = new Dictionary<string, DateTimeOffset>();
        readonly HashSet<string> gone;
        readonly KeyBook keys;
        readonly string openKey;
        GateMemory m;
        long floorAt, saidAt;
        DateTimeOffset? said;                                      // the backend's own time, heard while this program runs

        /// <param name="openKey">The city's own open key, as its players see it.</param>
        /// <param name="roots">Our two root keys, as they stand in the program.</param>
        public CityGate(GateMemory memory, TimeProvider clock, string openKey, IReadOnlyList<string> roots)
        {
            this.openKey = openKey; keys = new KeyBook(memory.World, roots, memory.Keys);
            m = memory with { Banned = new Dictionary<string, DateTimeOffset?>(memory.Banned) }; pc = clock; floorAt = pc.GetTimestamp(); gone = new HashSet<string>(memory.Gone);
        }
        public static GateMemory Fresh(string world, string community) =>
            new GateMemory(world, community, "0", 0, DateTimeOffset.MinValue, KeysMemory.None, new Dictionary<string, DateTimeOffset?>(), new List<string>());

        /// <summary>Never earlier than anything known before; between two looks the running time of the program counts (PASS-8).</summary>
        public DateTimeOffset Now()
        {
            var ran = pc.GetElapsedTime(floorAt);
            var least = m.Floor == DateTimeOffset.MinValue ? m.Floor : m.Floor + ran;
            var now = pc.GetUtcNow();
            if (now < least) now = least;
            // told the time in this run, we do not believe a clock that is far ahead of it: bans would end early
            if (said is { } s && s + pc.GetElapsedTime(saidAt) is var right && now > right + Slack) now = right;
            m = m with { Floor = now }; floorAt = pc.GetTimestamp();
            return now;
        }
        public GateMemory Memory() { Now(); return m with { Keys = keys.Memory(), Gone = gone.ToList(), Banned = new Dictionary<string, DateTimeOffset?>(m.Banned) }; }
        public string After => m.After;

        /// <summary>Takes over an answer to "everything after N". The same one twice changes nothing, and neither does an older one that arrives late. null = taken over; else why not, and then nothing in it counts but the list of keys.</summary>
        public string? Take(NewsAnswer a)
        {
            Now();
            keys.Take(a.Keys);                                     // an older list, or a broken one, leaves the one we have
            var o = keys.Open(a.Orders, Kinds.Orders, Json.Default.OrdersBody, m.Community, out var why);
            if (o == null) return why;
            if (o.Orders == null || o.Orders.Any(i => i?.Who == null || i.Until <= 0)) return Refusals.BrokenText;
            var now = DateTimeOffset.FromUnixTimeMilliseconds(o.Now); var read = long.Parse(m.After);
            if (now > m.Floor) { m = m with { Floor = now }; floorAt = pc.GetTimestamp(); }
            if (o.Next < read || o.Life < m.Life || o.Next == read && now < m.Heard) { m = m with { Life = Math.Max(o.Life, m.Life) }; return Refusals.NotNewer; }
            if (o.After > read) return Refusals.OrdersMissing;
            // the newest word of the backend also puts right a clock that had run ahead
            // (not the same answer once more: its time is long past)
            if (o.Next > read || now > m.Heard)
            {
                // it may have been long on its way: never earlier than what we were told before and the time since
                var right = said is { } s && s + pc.GetElapsedTime(saidAt) is var ran && ran > now ? ran : now;
                said = right; saidAt = floorAt = pc.GetTimestamp(); m = m with { Floor = right, Heard = now };
            }
            foreach (var i in o.Orders.Where(i => i.N > read))
                switch (i.Kind)
                {
                    case NewsKinds.Banned: m.Banned[i.Who] = i.Until is { } end ? DateTimeOffset.FromUnixTimeSeconds(end) : (DateTimeOffset?)null; break;
                    case NewsKinds.Unbanned: m.Banned.Remove(i.Who); break;
                    case NewsKinds.Gone: m.Banned.Remove(i.Who); gone.Add(i.Who); break;
                }
            m = m with { After = o.Next.ToString(), Life = Math.Max(o.Life, m.Life) };
            return null;
        }

        /// <summary>For one who connects. The caller limits how many one address may ask for; here only the memory is limited.</summary>
        public string Challenge()
        {
            var now = Now();
            foreach (var old in open.Where(o => o.Value < now).Select(o => o.Key).ToList()) open.Remove(old);
            if (open.Count >= MostOpenChallenges) open.Remove(open.OrderBy(o => o.Value).First().Key);
            var b = new byte[32]; RandomNumberGenerator.Fill(b);
            var c = Paper.Text(b); open[c] = now + ChallengeLife; return c;
        }

        /// <summary>null = come in, and <paramref name="person"/> is who he is here.</summary>
        public string? Check(string pass, string challenge, string proof, out string? person)
        {
            person = null;
            var now = Now();
            var asked = open.Remove(challenge, out var until) && until >= now;      // each number counts once, also when the rest is wrong
            var withdrawn = false; ECDsa? ours = null;
            var body = Paper.Read(pass, kid => { withdrawn = keys.Withdrawn(kid); return ours = keys.Of(Kinds.Pass, kid) is { } k ? Paper.PublicKey(k) : null; }, out var why); ours?.Dispose();
            if (body == null) return withdrawn ? Refusals.PassKeyWithdrawn : why;
            if (body.World != m.World) return Refusals.PassBad;
            if (body.Community != m.Community) return Refusals.PassOtherServer;
            if (now.ToUnixTimeSeconds() >= body.Until) return Refusals.PassOld;
            if (now + Slack < DateTimeOffset.FromUnixTimeSeconds(body.From)) return Refusals.PassEarly;
            if (body.Life < m.Life) return Refusals.PassRenew;
            using var player = Paper.PublicKey(body.PlayerKey);
            var sig = Paper.Bytes(proof);
            if (!asked || player == null || sig == null || !player.VerifyData(Paper.Proof(m.Community, challenge, openKey), sig, HashAlgorithmName.SHA256)) return Refusals.PassNotHolder;
            if (gone.Contains(body.Person)) return Refusals.Gone;
            if (m.Banned.TryGetValue(body.Person, out var end) && (end == null || end > now)) return Refusals.Banned;
            person = body.Person;
            return null;
        }
    }
}
