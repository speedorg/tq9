using System.Diagnostics;
using System.Security.Cryptography;

namespace Online.Contract
{
    /// <summary>What a city keeps on its disk about us, so that it can go on alone after a restart.</summary>
    public sealed record GateMemory(string World, string Community, string After, long Life, DateTimeOffset Floor, PassKey[] Keys,
        Dictionary<string, DateTimeOffset?> Banned, List<string> Gone, DateTimeOffset Heard = default);

    /// <summary>The door of a city: decides without a network who comes in (PASS-2 to 10). One thread at a time.</summary>
    public sealed class CityGate
    {
        static readonly TimeSpan Slack = TimeSpan.FromMinutes(5), ChallengeLife = TimeSpan.FromMinutes(1);
        const int MostOpenChallenges = 1000;
        readonly TimeProvider pc;
        readonly Dictionary<string, DateTimeOffset> open = new Dictionary<string, DateTimeOffset>();
        readonly Dictionary<string, ECDsa> keys = new Dictionary<string, ECDsa>();
        readonly HashSet<string> gone;
        GateMemory m;
        long floorAt, saidAt;
        DateTimeOffset? said;                                      // the backend's own time, heard while this program runs

        public CityGate(GateMemory memory, TimeProvider clock)
        {
            m = memory with { Banned = new Dictionary<string, DateTimeOffset?>(memory.Banned) }; pc = clock; floorAt = pc.GetTimestamp(); gone = new HashSet<string>(memory.Gone); Load();
        }
        public static GateMemory Fresh(string world, string community) =>
            new GateMemory(world, community, "0", 0, DateTimeOffset.MinValue, Array.Empty<PassKey>(), new Dictionary<string, DateTimeOffset?>(), new List<string>());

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
        public GateMemory Memory() { Now(); return m with { Gone = gone.ToList(), Banned = new Dictionary<string, DateTimeOffset?>(m.Banned) }; }
        public string After => m.After;

        /// <summary>Takes over an answer to "everything after N". The same one twice changes nothing, and neither does an older one that arrives late.</summary>
        public void Take(NewsAnswer a)
        {
            Now();
            if (a.Now > m.Floor) { m = m with { Floor = a.Now }; floorAt = pc.GetTimestamp(); }
            var read = long.Parse(m.After);
            // once withdrawn, for ever withdrawn; that counts in an old answer too
            var dead = m.Keys.Concat(a.Keys).Where(k => k.Withdrawn).GroupBy(k => k.Kid).Select(g => g.First()).ToArray();
            PassKey[] Without(IEnumerable<PassKey> all) => all.Where(k => !dead.Any(d => d.Kid == k.Kid)).Concat(dead).ToArray();
            var late = long.Parse(a.Next) < read || a.Life < m.Life || long.Parse(a.Next) == read && a.Now < m.Heard;
            if (late) { m = m with { Keys = Without(m.Keys), Life = Math.Max(a.Life, m.Life) }; Load(); return; }
            // the newest word of the backend also puts right a clock that had run ahead
            // (not the same answer once more: its time is long past)
            if (long.Parse(a.Next) > read || a.Now > m.Heard) 
            {
                // it may have been long on its way: never earlier than what we were told before and the time since
                var right = said is { } s && s + pc.GetElapsedTime(saidAt) is var ran && ran > a.Now ? ran : a.Now;
                said = right; saidAt = floorAt = pc.GetTimestamp(); m = m with { Floor = right, Heard = a.Now };
            }
            foreach (var i in a.Items.Where(i => long.Parse(i.N) > read))
                switch (i.Kind)
                {
                    case NewsKinds.Banned: m.Banned[i.Person] = i.Until; break;
                    case NewsKinds.Unbanned: m.Banned.Remove(i.Person); break;
                    case NewsKinds.Gone: m.Banned.Remove(i.Person); gone.Add(i.Person); break;
                }
            m = m with { After = a.Next, Life = Math.Max(a.Life, m.Life), Keys = Without(a.Keys.Length > 0 ? a.Keys : m.Keys) };
            Load();
        }
        void Load()
        {
            foreach (var k in keys.Values) k.Dispose();
            keys.Clear();
            foreach (var k in m.Keys) if (!k.Withdrawn && Paper.PublicKey(k.Public) is { } e) keys[k.Kid] = e;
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
            var withdrawn = false;
            var body = Paper.Read(pass, kid => { withdrawn = m.Keys.Any(k => k.Kid == kid && k.Withdrawn); return keys.TryGetValue(kid, out var k) ? k : null; }, out var why);
            if (body == null) return withdrawn ? Refusals.PassKeyWithdrawn : why;
            if (body.World != m.World) return Refusals.PassBad;
            if (body.Community != m.Community) return Refusals.PassOtherServer;
            if (now.ToUnixTimeSeconds() >= body.Until) return Refusals.PassOld;
            if (now + Slack < DateTimeOffset.FromUnixTimeSeconds(body.From)) return Refusals.PassEarly;
            if (body.Life < m.Life) return Refusals.PassRenew;
            using var player = Paper.PublicKey(body.PlayerKey);
            var sig = Paper.Bytes(proof);
            if (!asked || player == null || sig == null || !player.VerifyData(Paper.Proof(m.Community, challenge), sig, HashAlgorithmName.SHA256)) return Refusals.PassNotHolder;
            if (gone.Contains(body.Person)) return Refusals.Gone;
            if (m.Banned.TryGetValue(body.Person, out var end) && (end == null || end > now)) return Refusals.Banned;
            person = body.Person;
            return null;
        }
    }
}
