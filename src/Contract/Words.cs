using System.Text.Json;
using System.Text.Json.Serialization;

namespace Online.Contract
{
    /// <summary>Every "no" the backend or a city can say. Words are only added, never changed (SHELL-12).</summary>
    public static class Refusals
    {
        public const string BadRequest = "bad-request", SlowDown = "slow-down", TryAgain = "try-again", Shut = "shut", TooOld = "too-old";
        public const string TicketBad = "ticket-bad", TicketOld = "ticket-old", TicketUsed = "ticket-used", WrongGame = "wrong-game";
        public const string Banned = "banned", SessionOver = "session-over", OwnsCommunity = "owns-community", JournalAway = "journal-away";
        public const string TooMany = "too-many", BadName = "bad-name", NotYours = "not-yours", NoSuchCommunity = "no-such-community";
        public const string KeyUsedElsewhere = "key-used-elsewhere", BadKey = "bad-key", NoSuchAccount = "no-such-account";
        // said by a city, without us
        public const string PassBad = "pass-bad", PassOld = "pass-old", PassEarly = "pass-early", PassOtherServer = "pass-other-server",
            PassKeyUnknown = "pass-key-unknown", PassKeyWithdrawn = "pass-key-withdrawn", PassNotHolder = "pass-not-holder", PassRenew = "pass-renew", Gone = "gone";

        public static readonly string[] All =
        {
            BadRequest, SlowDown, TryAgain, Shut, TooOld, TicketBad, TicketOld, TicketUsed, WrongGame, Banned, SessionOver, OwnsCommunity, JournalAway,
            TooMany, BadName, NotYours, NoSuchCommunity, KeyUsedElsewhere, BadKey, NoSuchAccount,
            PassBad, PassOld, PassEarly, PassOtherServer, PassKeyUnknown, PassKeyWithdrawn, PassNotHolder, PassRenew, Gone,
        };
    }

    /// <summary>Kinds of login for <c>token</c>, which speaks the usual form language of OAuth 2.</summary>
    public static class Grants
    {
        public const string Ticket = "urn:game:ticket", Test = "urn:game:test", Refresh = "refresh_token";
    }

    public static class Heads { public const string Words = "X-Words", Trace = "X-Trace"; public const int Newest = 1; }

    // Ids and numbers beyond 2^53 are text.
    public sealed record No(string Refusal, int? RetryAfter = null, string? Case = null, DateTimeOffset? Until = null, string[]? Which = null);
    public sealed record Yes(bool Done = true);
    public sealed record ChallengeAnswer(string Challenge, DateTimeOffset Until);
    public sealed record TokenAnswer(
        [property: JsonPropertyName("access_token")] string AccessToken, [property: JsonPropertyName("refresh_token")] string RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
    public sealed record MeAnswer(string Account);
    public sealed record RegisterAsk(string Request, string Name);
    public sealed record RegisterAnswer(string Community, string? Key, bool Again);
    public sealed record CommunityAsk(string Community);
    public sealed record NewKeyAsk(string Request, string Community);
    public sealed record NewKeyAnswer(string? Key, bool Again);
    public sealed record PassAsk(string Community, string PlayerKey);
    public sealed record PassAnswer(string Pass, string Person, DateTimeOffset Until);
    public sealed record AliveAsk(int Port, int Players, int Places, string Version);
    public sealed record AliveAnswer(int NextSeconds, string News, DateTimeOffset Now);
    public sealed record NewsItem(string N, string Kind, string Person, DateTimeOffset? Until);
    public sealed record PassKey(string Kid, string Public, bool Withdrawn);
    public sealed record NewsAnswer(NewsItem[] Items, string Next, long Life, DateTimeOffset Now, PassKey[] Keys);
    public sealed record KeysAnswer(string World, PassKey[] Keys);
    public sealed record ServerRow(string Community, string Name, string Address, int Port, int Players, int Places, string Version);
    public sealed record ServersAnswer(DateTimeOffset Made, ServerRow[] Servers);
    public sealed record WellAnswer(bool Open, long Life, string Copy);
    public sealed record BanAsk(string Request, string Account, string Reason, DateTimeOffset? Until, string By, string? Note);
    public sealed record StaffAsk(string Account, string By);
    public sealed record UnbanAsk(string Request, string Account, string By);
    public sealed record WithdrawAsk(string Kid, string By);

    public static class NewsKinds { public const string Banned = "banned", Unbanned = "unbanned", Gone = "gone"; }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(No)), JsonSerializable(typeof(Yes)), JsonSerializable(typeof(ChallengeAnswer)), JsonSerializable(typeof(TokenAnswer))]
    [JsonSerializable(typeof(MeAnswer)), JsonSerializable(typeof(RegisterAsk)), JsonSerializable(typeof(RegisterAnswer)), JsonSerializable(typeof(CommunityAsk))]
    [JsonSerializable(typeof(NewKeyAsk)), JsonSerializable(typeof(NewKeyAnswer)), JsonSerializable(typeof(PassAsk)), JsonSerializable(typeof(PassAnswer)), JsonSerializable(typeof(AliveAsk))]
    [JsonSerializable(typeof(AliveAnswer)), JsonSerializable(typeof(NewsAnswer)), JsonSerializable(typeof(KeysAnswer)), JsonSerializable(typeof(ServersAnswer))]
    [JsonSerializable(typeof(WellAnswer)), JsonSerializable(typeof(BanAsk)), JsonSerializable(typeof(StaffAsk)), JsonSerializable(typeof(UnbanAsk)), JsonSerializable(typeof(WithdrawAsk))]
    [JsonSerializable(typeof(PassHead)), JsonSerializable(typeof(PassBody)), JsonSerializable(typeof(GateMemory))]
    public sealed partial class Json : JsonSerializerContext { }
}

namespace System.Runtime.CompilerServices
{
#if NETSTANDARD2_1
    internal static class IsExternalInit { }
#endif
}
