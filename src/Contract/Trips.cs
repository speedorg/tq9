using System;

namespace Online.Contract
{
    // A trip: one character goes from its community (home) to another one and back. Person is always the number by which the community that asks or reads knows him.

    /// <summary>What a decided call can say besides yes. Words are only added.</summary>
    public static class TripWhy
    {
        // of the target
        public const string Full = "full", Trial = "trial", Closing = "closing", NotAllowed = "not-allowed";
        // ours
        public const string NoAnswer = "no-answer", NotHere = "not-here", OldHandOver = "old-hand-over", NoCard = "no-card", NoSuchCommunity = "no-such-community", OtherOwner = "other-owner", Busy = "busy",
            GoneSince = "gone", PutBack = "put-back", OlderLifeRuns = "older-life-runs", ClockDiffers = "clock-differs";
        public static readonly string[] OfTheTarget = { Full, Trial, Closing, NotAllowed };
    }
    /// <param name="Number">His hand-over number: in a call the new one, one higher than before; else the one he has.</param>
    /// <param name="Home">His community; left out = the one that asks.</param>
    public sealed record Mover(string Person, long Number, string? Home = null);
    /// <summary>Where we have him now. A community takes over only what has a higher number than its own, or the number of the call it waits for.</summary>
    public sealed record Stands(string Home, string Person, long Number, bool Here);
    /// <summary>Asked again with the same number until the answer is on the disk: the letter or its answer can be lost.</summary>
    public sealed record LeaveAsk(string Call, string To, int Life, Mover[] People);
    /// <summary>Each is judged by himself, and the call always ends with yes. The answer says where everybody is: whoever is still Here (held by an older life, or under another number) stays a guest, and a new call asks for him.</summary>
    public sealed record ReturnAsk(string Call, int Life, Mover[] People);
    /// <param name="State">open, yes, no. Yes and no are for ever.</param>
    /// <param name="People">Whom a no does not name we do not know (made after a copy of ours that was put back, or deleted): he has not left, his number is used up.</param>
    /// <param name="Centre">Our own life: an answer of an older one counts no more.</param>
    public sealed record CallAnswer(string Call, string State, string? Why, Stands[] People, long Centre);
    /// <param name="Room">True only when the places are written down on the target's disk.</param>
    public sealed record ReserveAsk(string From, string Call, int Life, bool Room, string? Why = null);
    public sealed record WorkAsk(int Life);
    public sealed record Arrival(string From, string Call, Mover[] People);
    /// <summary>Everything that waits for this community, until it says done.</summary>
    /// <param name="Answers">Its own calls that are decided.</param>
    /// <param name="Reserve">Groups that want to come: write places down, then send reserve.</param>
    /// <param name="Come">They are here now; they sleep until a permission names them.</param>
    /// <param name="Back">Its own people who are home again.</param>
    /// <param name="LetGo">Guests who called home: send return for them.</param>
    public sealed record WorkAnswer(CallAnswer[] Answers, Arrival[] Reserve, Arrival[] Come, Stands[] Back, Mover[] LetGo, int NextSeconds, long Centre);
    /// <param name="Took">False: the places had been given back before. Then we send them home.</param>
    public sealed record Came(string From, string Call, bool Took);
    public sealed record DoneAsk(int Life, string[]? Answers = null, Came[]? Come = null, Mover[]? Back = null);
    /// <param name="Ran">Its running clock in milliseconds; it must count sleep and pauses too.</param>
    /// <param name="Heard">The stamp of an answer it heard at least a minute ago, the newest such one; none after a start of its program.</param>
    /// <param name="HeardRan">Its running clock when it heard that answer.</param>
    /// <param name="Guests">All its guests, with the numbers it has.</param>
    public sealed record PermissionAsk(int Life, long Ran, string? Heard, long HeardRan, Mover[] Guests);
    /// <param name="Ran">The moment it asked, by its own clock: so many Seconds from there it may use the named ones.</param>
    /// <param name="LetGo">They called home: send return for them.</param>
    /// <param name="Drop">They are not here any more.</param>
    /// <param name="After">When asking again can help.</param>
    /// <param name="Stamp">To be kept with the clock of this moment, for a later question.</param>
    public sealed record PermissionAnswer(bool Given, string? Why, long Ran, int Seconds, Mover[] Named, Mover[] LetGo, Stands[] Drop, DateTimeOffset? After, string Stamp, long Centre);
    /// <param name="Request">Kept by the community before it asks: sent again, it is the same new life.</param>
    /// <param name="Life">Its newest life as far as it knows: from its disk, or from the refusal old-life. A question that was overtaken by a newer one makes no life.</param>
    public sealed record KnowAsk(string Request, int Life);
    /// <param name="Call">The call that brought him; From is his home.</param>
    public sealed record Guest(string From, string Call, string Person, long Number);
    /// <param name="Life">The life of this community from now on. Nothing its older one sends counts any more.</param>
    public sealed record KnowAnswer(int Life, Stands[] Residents, Guest[] Guests, DateTimeOffset? NoPermissionBefore, long Centre);
    /// <param name="Number">The number of the stay he wants to end; sent late, it ends no other.</param>
    public sealed record CallHomeAsk(string Home, long Number);
    /// <param name="Until">At this moment he is home, whatever the other community does.</param>
    public sealed record Stay(string Home, string At, long Number, bool CalledHome, DateTimeOffset? Until);
    public sealed record StaysAnswer(Stay[] Stays);
}
