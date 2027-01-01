using System.Diagnostics;
using System.Security.Cryptography;

namespace Online.Contract
{
    /// <summary>The highest seat pass somebody came in with, and until when it was good: when that is over no lower one can count either.</summary>
    public sealed record SeatUsed(long Number, long Until);
    /// <summary>What a city keeps on its disk about us, so that it can go on alone after a restart.</summary>
    /// <param name="Floor">The latest time it ever knew, moved on by what the program ran.</param>
    /// <param name="Locked">Who asked to be deleted and can still take it back, with the number of the deletion.</param>
    /// <param name="Seats">For each person and key of ours, as "person key": is a key withdrawn, anybody may have written its numbers, and they count no more; those of the other keys do.</param>
    /// <param name="Back">The signed texts that call files and programs back, also those whose time has not come and those whose key it does not know yet.</param>
    /// <param name="Unlisted">Until then it does not stand in our list, in seconds.</param>
    /// <param name="Heard">The latest time that we told it, moved on by what the program ran: so late it is for certain.</param>
    /// <param name="By">The names of our keys that signed what stands here.</param>
    /// <param name="Taken">For each person of whom something was taken back: from which number on a statement of his looks counts.</param>
    public sealed record GateMemory(string World, string Community, string After, long Life, DateTimeOffset Floor, KeysMemory Keys,
        Dictionary<string, DateTimeOffset?> Banned, List<string> Gone, string[]? By = null, Dictionary<string, long>? Locked = null, Dictionary<string, SeatUsed>? Seats = null, string[]? Back = null, long? Unlisted = null, DateTimeOffset? Heard = null, Dictionary<string, long>? Taken = null);

    /// <summary>The door of a city: decides without a network who comes in (PASS-2 to 10). One thread at a time.</summary>
    public sealed class CityGate
    {
        static readonly TimeSpan Slack = TimeSpan.FromMinutes(5), ChallengeLife = TimeSpan.FromMinutes(1), AnswerLife = TimeSpan.FromMinutes(1);
        static readonly long Last = DateTimeOffset.MaxValue.ToUnixTimeSeconds() - 366 * 86_400;      // with room to add to it
        const int MostOpenChallenges = 1000;
        readonly TimeProvider pc;
        readonly Dictionary<string, DateTimeOffset> open = new Dictionary<string, DateTimeOffset>();
        readonly KeyBook keys;
        readonly string openKey;
        HashSet<string> gone;
        Dictionary<string, long> locked, taken;
        readonly Dictionary<string, SeatUsed> seats;               // what happened here, not what we said: asking anew leaves it alone
        GateMemory m;
        string asked = "";                                         // the random word of the newest question
        long askedAt, floorAt, saidAt;
        DateTimeOffset? said;                                      // our own time, told in answer to a question of this run
        CityGate? anew;                                            // what is read again from the start, while the old still counts

        /// <param name="openKey">The city's own open key, as its players see it.</param>
        /// <param name="roots">Our two root keys, as they stand in the program.</param>
        public CityGate(GateMemory memory, TimeProvider clock, string openKey, IReadOnlyList<string> roots) : this(memory, clock, openKey, new KeyBook(memory.World, roots, memory.Keys)) { }
        CityGate(GateMemory memory, TimeProvider clock, string openKey, KeyBook keys)
        {
            this.openKey = openKey; this.keys = keys; seats = new Dictionary<string, SeatUsed>(memory.Seats ?? new Dictionary<string, SeatUsed>());
            m = memory with { Banned = new Dictionary<string, DateTimeOffset?>(memory.Banned) }; pc = clock; floorAt = pc.GetTimestamp(); gone = new HashSet<string>(memory.Gone); locked = new Dictionary<string, long>(memory.Locked ?? new Dictionary<string, long>()); taken = new Dictionary<string, long>(memory.Taken ?? new Dictionary<string, long>()); passedOver = memory.Taken == null && memory.After != "0";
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
            if (Said() is { } right && now > right + Slack) now = right;
            m = m with { Floor = now }; floorAt = pc.GetTimestamp();
            return now;
        }
        DateTimeOffset? Said() => said is { } s ? s + pc.GetElapsedTime(saidAt) : (DateTimeOffset?)null;
        /// <summary>So late it is for certain, as far as we told it: a clock that is a little ahead of ours ends no ban early and calls nothing back early.</summary>
        DateTimeOffset Sure(DateTimeOffset here) { var sure = Said() ?? (m.Heard > here - Slack ? m.Heard.Value : here - Slack); return sure < here ? sure : here; }
        public GateMemory Memory() { Now(); return m with { Heard = Said() ?? m.Heard, Keys = keys.Memory(), Gone = gone.ToList(), Locked = new Dictionary<string, long>(locked), Taken = passedOver ? null : new Dictionary<string, long>(taken), Seats = new Dictionary<string, SeatUsed>(seats), Banned = new Dictionary<string, DateTimeOffset?>(m.Banned) }; }

        /// <summary>After which number to ask. Was one of the keys withdrawn that signed what we know, somebody else may have written it: then everything is asked anew, and until the whole of it is here the old counts (KEY-6). The same after a program that did not know every kind (OUT-6).</summary>
        public string After => Doubt ? anew == null || anew.Doubt ? "0" : anew.m.After : m.After;
        /// <summary>A program that did not know looks-changed has read the news before: it may have passed one over.</summary>
        bool passedOver;
        bool Doubt => passedOver || m.By != null && m.By.Any(keys.Withdrawn);
        /// <summary>The next question to `news`. As long as an answer brings something, ask again at once.</summary>
        public string Question()
        {
            var b = new byte[16]; RandomNumberGenerator.Fill(b); asked = Paper.Text(b); askedAt = pc.GetTimestamp();
            return "after=" + After + "&ask=" + asked + "&knows=" + NewsKinds.LooksChanged;
        }
        /// <summary>The list of our keys, from whoever brings it: a player has it with his pass. So a city that cannot reach us learns of a new key and of a withdrawn one (KEY-6).</summary>
        public string? TakeKeys(string text) => text == keys.Text ? null : keys.Take(text);
        /// <summary>Rises with each new list and each key that we hear is withdrawn: then a text that was good before is looked at again.</summary>
        public int KeyChanges => keys.Changes;
        /// <summary>Rises whenever we hear that something was taken from somebody: his kept text is looked at again.</summary>
        public int LooksChanges { get; private set; }

        /// <summary>Takes over an answer. The same one twice changes nothing, and neither does an older one that arrives late. null = taken over; else why not, and then nothing in it counts but the list of keys.</summary>
        public string? Take(NewsAnswer a)
        {
            Now();
            TakeKeys(a.Keys);                                      // an older list, or a broken one, leaves the one we have
            var o = keys.Open(a.Orders, Kinds.Orders, Json.Default.OrdersBody, m.Community, out var why);
            if (o == null) return why;
            if (!Whole(o)) return Refusals.BrokenText;
            // only the answer to the question just asked knows what time it is now
            var fresh = asked != "" && o.Ask == asked && pc.GetElapsedTime(askedAt) < AnswerLife; var by = Signed.KeyName(a.Orders);
            if (!Doubt) return Put(o, by, fresh);
            if (!fresh) return Refusals.NotNewer;
            if (anew == null || anew.Doubt) anew = new CityGate(Fresh(m.World, m.Community), pc, openKey, keys);
            if (anew.Put(o, by, true) is { } no) return no;
            if (o.Next == o.After) { m = anew.m; passedOver = false; gone = anew.gone; locked = anew.locked; taken = anew.taken; LooksChanges++; said = anew.said; saidAt = anew.saidAt; floorAt = anew.floorAt; anew = null; }      // nothing comes after it: this is the whole
            return null;
        }
        string? Put(OrdersBody o, string by, bool fresh)
        {
            var now = DateTimeOffset.FromUnixTimeMilliseconds(o.Now); var read = long.Parse(m.After);
            if (o.Next < read || o.Life < m.Life) return Refusals.NotNewer;
            if (o.After > read) return Refusals.OrdersMissing;
            // it also puts right a clock that had run ahead; any other answer can only say that it is not earlier than this
            if (fresh || Said() is { } t && now > t) { said = Said() is { } ran && ran > now ? ran : now; saidAt = pc.GetTimestamp(); }
            if (fresh || now > m.Floor) { m = m with { Floor = fresh ? said!.Value : now }; floorAt = pc.GetTimestamp(); }
            foreach (var i in o.Orders.Where(i => i.N > read))
                switch (i.Kind)
                {
                    case NewsKinds.Banned: m.Banned[i.Who!] = i.Until is { } end && end < Last ? DateTimeOffset.FromUnixTimeSeconds(end) : (DateTimeOffset?)null; break;
                    case NewsKinds.Unbanned: m.Banned.Remove(i.Who!); break;
                    case NewsKinds.Locked: if (!gone.Contains(i.Who!)) locked[i.Who!] = i.Deletion ?? 0; break;
                    case NewsKinds.Stays: Settle(i.Who!, false, i.Deletion ?? 0); break;
                    case NewsKinds.Gone: Settle(i.Who!, true, 0); break;
                    case NewsKinds.FileBack: case NewsKinds.Build: Call(i); break;
                    // never lower: whatever comes late or twice changes nothing
                    case NewsKinds.LooksChanged: if (!gone.Contains(i.Who!) && !(taken.TryGetValue(i.Who!, out var low) && low >= i.Taken)) { taken[i.Who!] = i.Taken!.Value; LooksChanges++; } break;
                    case NewsKinds.Place: m = m with { Unlisted = i.Until ?? long.MaxValue }; break;
                }
            m = m with { After = o.Next.ToString(), Life = o.Life, By = With(by) };
            return null;
        }
        /// <summary>An order to all cities counts only by its text, signed with the second key; the words beside it are only for reading. The text is kept as it is and looked at whenever our keys change:
        /// its key may come to us after it, and may be withdrawn later. Without a good text the number is taken and nothing else: it must not stop the orders after it.</summary>
        void Call(Order i)
        {
            var all = m.Back ?? Array.Empty<string>(); if (i.Text == null || i.Text.Length > Paper.MaxLength || all.Contains(i.Text)) return;
            if (keys.Open(i.Text, Kinds.Bulk, Json.Default.BulkBody, null, out var why) is { } b ? b.Fits() : why == Refusals.WrongKey) m = m with { Back = all.Append(i.Text).ToArray() };
        }
        (string[]? Texts, int Keys, BulkBody[] Good) looked = (null, -1, Array.Empty<BulkBody>());
        /// <summary>All that count, also those whose time has not come: for the owner to see.</summary>
        public IReadOnlyList<BulkBody> Backs()
        {
            if (m.Back != looked.Texts || keys.Changes != looked.Keys) looked = (m.Back, keys.Changes, (m.Back ?? Array.Empty<string>()).Select(t => keys.Open(t, Kinds.Bulk, Json.Default.BulkBody, null, out _)).Where(b => b != null && b.Fits()).Select(b => b!).GroupBy(b => (b.Kind, b.What)).Select(g => g.OrderBy(b => b.From).First()).ToArray());
            return looked.Good;
        }
        /// <summary>Did we call this file (by its SHA-256) or this program (by its version) back, and has its time come? By our own time if we told it, else a little later than its clock says: one that is ahead must not shorten the wait.</summary>
        public bool IsBack(string kind, string what) { var here = Now(); var now = Sure(here).ToUnixTimeSeconds(); return Backs().Any(c => c.Kind == kind && c.What == what && c.From <= now); }
        /// <summary>Does it stand in our list, as far as we told it?</summary>
        public bool Listed => !(m.Unlisted > Now().ToUnixTimeSeconds());
        string[] With(string by) => m.By == null ? new[] { by } : m.By.Contains(by) ? m.By : m.By.Append(by).ToArray();
        bool Settle(string who, bool isGone, long deletion)
        {
            if (isGone) { m.Banned.Remove(who); locked.Remove(who); taken.Remove(who); gone.Add(who); return true; }
            return locked.TryGetValue(who, out var n) && n == deletion && locked.Remove(who);      // an old word about another deletion opens nothing
        }
        /// <summary>Our last word on a deletion, brought as a file by the player himself or the owner: for a city that does not hear us any more (DEL-9).</summary>
        public string? TakeFile(string text)
        {
            var d = keys.Open(text, Kinds.Deletion, Json.Default.DeletionBody, m.Community, out var why); if (d == null) return why;
            if (d.What != NewsKinds.Gone && d.What != NewsKinds.Stays || d.Who == null) return Refusals.BrokenText;
            if (!(gone.Contains(d.Who) && d.What == NewsKinds.Gone) && !(locked.TryGetValue(d.Who, out var n) && n == d.Deletion)) return Refusals.NoSuchDeletion;
            Settle(d.Who, d.What == NewsKinds.Gone, d.Deletion); m = m with { By = With(Signed.KeyName(text)) }; return null;
        }
        static readonly string[] OfPersons = { NewsKinds.Banned, NewsKinds.Unbanned, NewsKinds.Gone, NewsKinds.Locked, NewsKinds.Stays, NewsKinds.LooksChanged };
        /// <summary>The orders rise, lie after what was asked, and the last one is where it ends: so nothing can be passed over without a word.</summary>
        static bool Whole(OrdersBody o)
        {
            if (o.After < 0 || o.Life < 0 || o.Now <= 0 || o.Now / 1000 > Last || o.Orders == null) return false;
            var n = o.After;
            foreach (var i in o.Orders) { if (i?.Kind == null || i.Who == null && OfPersons.Contains(i.Kind) || i.Taken == null && i.Kind == NewsKinds.LooksChanged || i.Until <= 0 || i.N <= n) return false; n = i.N; }
            return o.Next == n;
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

        /// <summary>What this person may wear here, or null and why not (LOOKS-2). The city keeps the newest text of each and asks again after a start and whenever KeyChanges or LooksChanges has risen: one signed with a key that was withdrawn since counts no more, nor one that names something taken back since (OUT-6).</summary>
        /// <param name="had">The text it has of him already: an older one does not take its place. One that counts no more is in nobody's way.</param>
        public LooksBody? Looks(string text, string person, string? had, out string why)
        {
            var b = keys.Open(text, Kinds.Looks, Json.Default.LooksBody, m.Community, out why); if (b == null) return null;
            why = Refusals.BrokenText; if (b.May == null || b.May.Any(r => r?.Id == null || r.What == null) || b.Who == null) return null;
            why = Refusals.PassNotHolder; if (b.Who != person) return null;
            why = Refusals.NotNewer; if (taken.TryGetValue(b.Who, out var low) && b.Taken < low) return null;
            if (had != null && had != text && Looks(had, person, null, out _) is { } h && h.Number > b.Number) return null;
            why = ""; return b;
        }

        /// <summary>null = come in, and <paramref name="person"/> is who he is here.</summary>
        public string? Check(string pass, string challenge, string proof, out string? person)
        {
            person = null; challenge ??= ""; proof ??= "";
            var now = Now();
            var known = open.Remove(challenge, out var until) && until >= now;      // each number counts once, also when the rest is wrong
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
            if (!known || player == null || sig == null || !player.VerifyData(Paper.Proof(m.Community, challenge, openKey), sig, HashAlgorithmName.SHA256)) return Refusals.PassNotHolder;
            if (NotHere(body.Person, now) is { } no) return no;
            person = body.Person;
            return null;
        }
        string? NotHere(string who, DateTimeOffset now) =>
            gone.Contains(who) ? Refusals.Gone : locked.ContainsKey(who) ? Refusals.BeingSettled
            : m.Banned.TryGetValue(who, out var end) && (end == null || end > Sure(now)) ? Refusals.Banned : null;      // a clock a little ahead of ours ends no ban early

        /// <summary>A second player with a seat pass (SEAT-3, 4). null = come in. The city writes its memory down before he plays: the number is used now.</summary>
        /// <param name="pc">The mark of the PC on whose line he speaks.</param>
        /// <param name="life">The city's own life. After it was put back from a copy it has another one, and no older seat pass counts.</param>
        /// <param name="stands">His sitting under this number and this mark stands still (a cable was out): then the same number lets him in once more.</param>
        public string? Sit(string pass, string challenge, string proof, string pc, string life, bool stands, out string? person)
        {
            person = null; challenge ??= ""; proof ??= "";
            var now = Now(); var known = open.Remove(challenge, out var until) && until >= now;
            bool withdrawn = false, unknown = false;
            var b = keys.Open(pass, Kinds.Seat, Json.Default.SeatBody, m.Community, out var why, kid => { withdrawn = keys.Withdrawn(kid); unknown = keys.Of(Kinds.Seat, kid) == null; });
            if (b == null) return why == Refusals.OtherCity ? Refusals.PassOtherServer : why != Refusals.WrongKey ? Refusals.PassBad : withdrawn ? Refusals.PassKeyWithdrawn : unknown ? Refusals.PassKeyUnknown : Refusals.PassBad;
            if (b.Who == null || b.PlayerKey == null || b.At > Last || b.Until <= 0) return Refusals.PassBad;
            if (now.ToUnixTimeSeconds() >= b.Until) return Refusals.PassOld;
            if (now + Slack < DateTimeOffset.FromUnixTimeSeconds(b.At)) return Refusals.PassEarly;
            using var player = Paper.PublicKey(b.PlayerKey); var sig = Paper.Bytes(proof);
            if (!known || b.Pc != pc || player == null || sig == null || !player.VerifyData(Paper.Proof(m.Community, challenge, openKey), sig, HashAlgorithmName.SHA256)) return Refusals.PassNotHolder;
            // made before we were put back: we may not know his number any more, and no ban would reach him
            if (b.Life != life || b.Number >> 32 < m.Life) return Refusals.SeatPassOver;
            var used = seats.Where(s => s.Key.StartsWith(b.Who + " ", StringComparison.Ordinal) && !keys.Withdrawn(s.Key.Substring(b.Who.Length + 1))).Select(s => s.Value.Number).DefaultIfEmpty().Max();
            if (b.Number < used || b.Number == used && !stands) return Refusals.SeatPassOver;
            if (NotHere(b.Who, now) is { } no) return no;
            foreach (var old in seats.Where(s => s.Value.Until + 86_400 < now.ToUnixTimeSeconds()).Select(s => s.Key).ToList()) seats.Remove(old);
            seats[b.Who + " " + Signed.KeyName(pass)] = new SeatUsed(b.Number, b.Until); person = b.Who; return null;
        }
    }
}
