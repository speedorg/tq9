using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Online.Contract
{
    // A trip: one character goes from its community (home) to another one and back. Person is always the number by which the community that asks or reads knows him.

    /// <summary>What a decided call can say besides yes. Words are only added.</summary>
    public static class TripWhy
    {
        // of the target
        public const string Full = "full", Trial = "trial", Closing = "closing", NotAllowed = "not-allowed";
        // ours
        public const string NoAnswer = "no-answer", NotHere = "not-here", OldHandOver = "old-hand-over", NotWelcome = "not-welcome", NoSuchCommunity = "no-such-community", OtherOwner = "other-owner", Busy = "busy",
            GoneSince = "gone", PutBack = "put-back", OlderLifeRuns = "older-life-runs", ClockDiffers = "clock-differs", ServiceEnded = "service-ended";
        public static readonly string[] OfTheTarget = { Full, Trial, Closing, NotAllowed };
    }
    /// <param name="Number">His hand-over number: in a call the new one, one higher than before; else the one he has.</param>
    /// <param name="Home">His community; left out = the one that asks.</param>
    public sealed record Mover(string Person, long Number, string? Home = null);
    /// <summary>Where we have him now. A community takes over only what has a higher number than its own, or the number of the call it waits for.</summary>
    public sealed record Stands(string Home, string Person, long Number, bool Here);
    /// <summary>Asked again with the same number until the answer is on the disk: the letter or its answer can be lost.</summary>
    public sealed record LeaveAsk(string Call, string To, string Life, Mover[] People);
    /// <summary>Each is judged by himself, and the call always ends with yes. The answer says where everybody is: whoever is still Here (held by an older life, or under another number) stays a guest, and a new call asks for him.</summary>
    public sealed record ReturnAsk(string Call, string Life, Mover[] People);
    /// <param name="State">open, yes, no. Yes and no are for ever.</param>
    /// <param name="People">Whom a no does not name we do not know (made after a copy of ours that was put back, or deleted): he has not left, his number is used up.</param>
    /// <param name="Centre">Our own life: an answer of an older one counts no more.</param>
    /// <param name="NotWelcome">With the reason not-welcome: who cannot come. Never why: only he himself hears that (trips/where).</param>
    public sealed record CallAnswer(string Call, string State, string? Why, Stands[] People, long Centre, string[]? NotWelcome = null);
    /// <param name="Room">True only when the places are written down on the target's disk.</param>
    /// <param name="NotWelcome">Who may not come, with the reason in a word of the target (a to z and "-", at most 40). Then Room is false and Why is left out.</param>
    public sealed record ReserveAsk(string From, string Call, string Life, bool Room, string? Why = null, Unwelcome[]? NotWelcome = null);
    /// <param name="Person">The number the target knows him by.</param>
    public sealed record Unwelcome(string Person, string Why);
    public sealed record WorkAsk(string Life);
    public sealed record Arrival(string From, string Call, Mover[] People);
    /// <summary>Everything that waits for this community, until it says done.</summary>
    /// <param name="Answers">Its own calls that are decided.</param>
    /// <param name="Reserve">Groups that want to come: write places down, then send reserve.</param>
    /// <param name="Come">They are here now; they sleep until a permission names them.</param>
    /// <param name="Back">Its own people who are home again.</param>
    /// <param name="LetGo">Guests who called home: send return for them.</param>
    /// <param name="Calls">All calls of this life that we have and for which it has not said done, also the open ones. It asks one work after the other, and forgets the number of a call only after done got its yes, when it sends the next work. Is there one here that it does not know, its disk was put back:
    /// it closes at once and names a new life. Left out are those from before a restore of ours.</param>
    public sealed record WorkAnswer(CallAnswer[] Answers, Arrival[] Reserve, Arrival[] Come, Stands[] Back, Mover[] LetGo, int NextSeconds, long Centre, string[] Calls);
    /// <param name="Took">False: the places had been given back before. Then we send them home.</param>
    public sealed record Came(string From, string Call, bool Took);
    public sealed record DoneAsk(string Life, string[]? Answers = null, Came[]? Come = null, Mover[]? Back = null);
    /// <param name="Ran">Its running clock in milliseconds; it must count sleep and pauses too.</param>
    /// <param name="Heard">The stamp of an answer it heard at least a minute ago, the newest such one; none after a start of its program.</param>
    /// <param name="HeardRan">Its running clock when it heard that answer.</param>
    /// <param name="Guests">All its guests, with the numbers it has.</param>
    public sealed record PermissionAsk(string Life, long Ran, string? Heard, long HeardRan, Mover[] Guests);
    /// <param name="Ran">The moment it asked, by its own clock: so many Seconds from there it may use the named ones.</param>
    /// <param name="LetGo">They called home: send return for them.</param>
    /// <param name="Drop">They are not here any more.</param>
    /// <param name="After">When asking again can help.</param>
    /// <param name="Stamp">To be kept with the clock of this moment, for a later question.</param>
    public sealed record PermissionAnswer(bool Given, string? Why, long Ran, int Seconds, Mover[] Named, Mover[] LetGo, Stands[] Drop, DateTimeOffset? After, string Stamp, long Centre);
    /// <summary>What do you know of me? The community names its life itself: a name nobody can guess and nobody had before, new each time it is put back from a copy. Sent again it is the same life.</summary>
    /// <param name="Before">The life we know, as far as it knows: from its copy, or from the refusal old-life. Null: we said that we know none.</param>
    public sealed record KnowAsk(string Life, string? Before);
    /// <param name="Call">The call that brought him; From is his home.</param>
    public sealed record Guest(string From, string Call, string Person, long Number);
    /// <summary>The head of the answer: this life counts from now on, and nothing an older one sends. The rest is fetched in parts and counts only as a whole.</summary>
    /// <param name="Revision">All parts are of this moment. What changed since comes with work and permission.</param>
    /// <param name="Sum">SHA-256 of all bytes, in hex.</param>
    /// <param name="Last">Its last hourly word that we have: from there on its copy knows nothing. The next word has a higher number. Is it of the very life that asks and later than the word on its disk, the city was put back and did not know: it names a new life.</param>
    public sealed record KnowAnswer(string Life, string Revision, int Parts, long Bytes, string Sum, DateTimeOffset? NoPermissionBefore, long Centre, WordAsk? Last = null)
    {
        /// <summary>What we know, if all parts are there and are the right ones; else null.</summary>
        public KnowBody? Whole(IReadOnlyList<KnowPart> parts)
        {
            if (parts.Count != Parts || parts.Where((p, i) => p?.Text == null || p.Revision != Revision || p.Part != i).Any()) return null;
            var all = new System.IO.MemoryStream(); foreach (var p in parts) { if (Paper.Bytes(p.Text) is not { } b) return null; all.Write(b, 0, b.Length); }
            var whole = all.ToArray(); return whole.Length == Bytes && SumOf(whole) == Sum ? JsonSerializer.Deserialize(whole, Json.Default.KnowBody) : null;
        }
        public static string SumOf(byte[] whole) { using var h = System.Security.Cryptography.SHA256.Create(); return BitConverter.ToString(h.ComputeHash(whole)).Replace("-", ""); }
    }
    public sealed record KnowBody(Stands[] Residents, Guest[] Guests);
    /// <param name="Part">From 0. Each can be asked for again.</param>
    public sealed record KnowPartAsk(string Life, string Revision, int Part);
    public sealed record KnowPart(string Revision, int Part, string Text);
    /// <param name="Number">The number of the stay he wants to end; sent late, it ends no other.</param>
    public sealed record CallHomeAsk(string Home, long Number);
    /// <param name="Until">At this moment he is home, whatever the other community does.</param>
    public sealed record Stay(string Home, string At, long Number, bool CalledHome, DateTimeOffset? Until);
    /// <summary>Why another community did not let him come. Only he himself gets this.</summary>
    public sealed record TurnedAway(string Home, string Call, string By, string Why, DateTimeOffset At);
    /// <param name="Turned">The last ten.</param>
    public sealed record StaysAnswer(Stay[] Stays, TurnedAway[] Turned);
}
