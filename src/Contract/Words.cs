using System.Text.Json;
using System.Text.Json.Serialization;

namespace Online.Contract
{
    /// <summary>Every "no" the backend or a city can say. Words are only added, never changed (SHELL-12).</summary>
    public static class Refusals
    {
        public const string BadRequest = "bad-request", SlowDown = "slow-down", TryAgain = "try-again", Shut = "shut";
        // too-old: this very call is older than we keep answers, final. other-words: the program that asks must be updated, nothing is decided
        public const string TooOld = "too-old", OtherWords = "other-words";
        public const string TicketBad = "ticket-bad", TicketOld = "ticket-old", TicketUsed = "ticket-used", WrongGame = "wrong-game";
        public const string Banned = "banned", SessionOver = "session-over", OwnsCommunity = "owns-community", JournalAway = "journal-away";
        public const string TooMany = "too-many", BadName = "bad-name", NotYours = "not-yours", NoSuchCommunity = "no-such-community";
        public const string KeyUsedElsewhere = "key-used-elsewhere", BadKey = "bad-key", NoSuchAccount = "no-such-account";
        // said by the till
        public const string SalesShut = "sales-shut", ShopAway = "shop-away", PriceChanged = "price-changed", NoSuchWare = "no-such-ware", PurseFull = "purse-full", NotEnough = "not-enough",
            NoSuchOrder = "no-such-order", NotPaid = "not-paid", Frozen = "frozen", TooLate = "too-late", HasCoins = "has-coins", AmountChanged = "amount-changed", BuyingLocked = "buying-locked", LookAgain = "look-again",
            NoPriceHere = "no-price-here", AmountNotAllowed = "amount-not-allowed", BuyerLocked = "buyer-locked", ClosedHere = "closed-here", LimitReached = "limit-reached", TooFresh = "too-fresh", NotInvited = "not-invited", ShareOver = "share-over";
        // about trips
        public const string TripsShut = "trips-shut", OldLife = "old-life", OlderLifeRuns = "older-life-runs", NoSuchCall = "no-such-call", NoSuchRevision = "no-such-revision", SetBack = "set-back", TooEarly = "too-early";
        // said by a city, without us
        public const string PassBad = "pass-bad", PassOld = "pass-old", PassEarly = "pass-early", PassOtherServer = "pass-other-server",
            PassKeyUnknown = "pass-key-unknown", PassKeyWithdrawn = "pass-key-withdrawn", PassNotHolder = "pass-not-holder", PassRenew = "pass-renew", Gone = "gone";
        // he asked us to delete him, and the days in which he can still take it back are running. With the number of the deletion and its day
        public const string BeingSettled = "being-settled", NoSuchDeletion = "no-such-deletion";
        // the code for a second player at one PC (SEAT)
        public const string NoSuchCode = "no-such-code", SeatPassOver = "seat-pass-over";
        // our end (END)
        public const string TwoKeysNeeded = "two-keys-needed", NotYet = "not-yet", ServiceEnded = "service-ended";
        // said by whoever opens a signed text
        public const string TooLarge = "too-large", BrokenText = "broken-text", UnknownKind = "unknown-kind", WrongKey = "wrong-key", OtherCity = "other-city", NotNewer = "not-newer", OrdersMissing = "orders-missing";

        public static readonly string[] All =
        {
            BadRequest, SlowDown, TryAgain, Shut, TooOld, OtherWords, TicketBad, TicketOld, TicketUsed, WrongGame, Banned, SessionOver, OwnsCommunity, JournalAway,
            TooMany, BadName, NotYours, NoSuchCommunity, KeyUsedElsewhere, BadKey, NoSuchAccount,
            SalesShut, ShopAway, PriceChanged, NoSuchWare, PurseFull, NotEnough, NoSuchOrder, NotPaid, Frozen, TooLate, HasCoins, AmountChanged, BuyingLocked, LookAgain, NoPriceHere, AmountNotAllowed, BuyerLocked, ClosedHere, LimitReached, TooFresh, NotInvited, ShareOver,
            TripsShut, OldLife, OlderLifeRuns, NoSuchCall, NoSuchRevision, SetBack, TooEarly,
            PassBad, PassOld, PassEarly, PassOtherServer, PassKeyUnknown, PassKeyWithdrawn, PassNotHolder, PassRenew, Gone, BeingSettled, NoSuchDeletion,
            NoSuchCode, SeatPassOver, TwoKeysNeeded, NotYet, ServiceEnded,
            TooLarge, BrokenText, UnknownKind, WrongKey, OtherCity, NotNewer, OrdersMissing,
        };
    }

    /// <summary>Kinds of login for <c>token</c>, which speaks the usual form language of OAuth 2.</summary>
    public static class Grants
    {
        public const string Ticket = "urn:game:ticket", Test = "urn:game:test", Refresh = "refresh_token";
    }

    public static class Heads { public const string Words = "X-Words", Trace = "X-Trace", Account = "X-Account", Buyer = "X-Buyer"; public const int Newest = 1; }

    // Ids and numbers beyond 2^53 are text.
    public sealed record No(string Refusal, int? RetryAfter = null, string? Case = null, DateTimeOffset? Until = null, string[]? Which = null, string? Life = null);
    public sealed record Yes(bool Done = true);
    public sealed record ChallengeAnswer(string Challenge, DateTimeOffset Until);
    public sealed record TokenAnswer(
        [property: JsonPropertyName("access_token")] string AccessToken, [property: JsonPropertyName("refresh_token")] string RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
    public sealed record MeAnswer(string Account);
    /// <param name="Open">The open key of the city. Its other half never leaves the city's machine.</param>
    public sealed record RegisterAsk(string Request, string Name, string Open);
    public sealed record RegisterAnswer(string Community, string? Key, bool Again);
    public sealed record CommunityAsk(string Community);
    /// <param name="Open">A new open key as well, when the old machine is lost or was broken into.</param>
    public sealed record NewKeyAsk(string Request, string Community, string? Open = null);
    public sealed record NewKeyAnswer(string? Key, bool Again);
    public sealed record PassAsk(string Community, string PlayerKey);
    /// <param name="City">The open key of the city he goes to: he shows the pass to nobody who has another one.</param>
    /// <param name="Keys">The signed list of our keys. He gives it to the city together with the pass.</param>
    public sealed record PassAnswer(string Pass, string Person, DateTimeOffset Until, string City, string Keys);
    /// <summary>What a city says of itself every 30 seconds. All of it but the port goes into the list as it is: we vouch for none of it.</summary>
    /// <param name="Port">0 = not to be reached by its network address, only by the relay.</param>
    /// <param name="Relay">A further address of a kind we know, as name:number.</param>
    /// <param name="Version">Of its program; 1 to 40 letters, no line breaks.</param>
    /// <param name="Set">Which content it runs; at most 40 letters, no line breaks.</param>
    /// <param name="Network">Only a program with the same number can go in.</param>
    /// <param name="Labels">One bit each, see Labels. Bits are only added; a program leaves alone what it does not know.</param>
    /// <param name="By">Who runs it, in the owner's own words; at most 40 letters, else it is left out.</param>
    /// <param name="Until">When it closes, in seconds since 1970, if it knows.</param>
    /// <param name="State">See CityStates.</param>
    public sealed record AliveAsk(int Port, int Players, int Places, string Version, string? Relay = null, string? Set = null, int Network = 0, int Labels = 0, string? By = null, long? Until = null, int State = CityStates.Open);
    public static class Labels { public const int Mods = 1, PrivatePc = 2, OwnerSeesAddress = 4, NoWordOfOurs = 8, Trial = 16, NewWithPlatform = 32, AsksPlatform = 64, HasGoods = 128, All = 65535; }
    public static class CityStates { public const int Open = 1, Full = 2, Closing = 3, Trial = 4; }
    /// <summary>Once an hour: how far the city is. It writes the word down before it sends it, and sends the same one until we say yes. So we notice a city that was put back from a copy although it does not know it itself (WORD).
    /// Also at every start, before it opens: the word that stands on its disk, once more, and then trips/work: does WorkAnswer.Calls name a call the city does not know, it was put back too. And a new one after each departure that got a yes, before it says done: a copy from before the departure is behind from then on.
    /// set-back and old-life end the word that waits: it is thrown away in the same step that writes down the new life (trips/know), and the next one has the number after KnowAnswer.Last.</summary>
    /// <param name="Life">The name of its life, as for the trips.</param>
    /// <param name="Number">One higher for each new word, over all lives. New ones are at least 10 seconds apart, else slow-down.</param>
    /// <param name="Change">The number of its last change that stands on the disk for certain, never of one that only the memory has.</param>
    /// <param name="Sum">Over its world at that change; at most 64 letters, digits, - and _.</param>
    public sealed record WordAsk(string Life, long Number, long Change, string Sum);
    /// <summary>A player's own PC says that it is in a city. Not the city says that: it could make visits up (PLAY-1).</summary>
    /// <param name="Pass">The pass it went in with.</param>
    public sealed record PlayingAsk(string Pass);
    public sealed record PlayingAnswer(int NextSeconds);
    /// <param name="Passes">These three say which part of us works, each for itself. A player who is refused a pass is never a sign that passes do not work.</param>
    public sealed record AliveAnswer(int NextSeconds, string News, DateTimeOffset Now, bool Passes = true, bool Trips = true, bool Orders = true, bool Ended = false);
    // a second player sits down at a PC with his own account and without logging in there (SEAT)
    /// <param name="PlayerKey">The open key this PC made for the seat.</param>
    /// <param name="Pc">The mark of the PC and Life the name of the city's life, both 32 signs 0 to f: the pass is good for these alone.</param>
    public sealed record SeatCodeAsk(string Community, string PlayerKey, string Pc, string Life);
    /// <param name="Code">To be shown on the screen.</param>
    /// <param name="Number">Only for the PC: with it the pass is fetched.</param>
    public sealed record SeatCodeAnswer(string Code, string Number, DateTimeOffset Until, int AskSeconds);
    public sealed record SeatAsk(string Code);
    /// <summary>Where he would sit down: he looks at it before he says yes.</summary>
    public sealed record SeatLookAnswer(string Community, string Name, DateTimeOffset Until);
    public sealed record SeatPassAsk(string Number);
    /// <param name="Pass">null = nobody has confirmed yet.</param>
    public sealed record SeatPassAnswer(string? Pass, string? Person = null, DateTimeOffset? Until = null, string? City = null, string? Keys = null);
    /// <summary>His PC asks when he goes to this city, not for all of them at once: two cities could match him by the moment.</summary>
    public sealed record LooksAsk(string Community);
    /// <param name="Text">Signed, kind statement. His PC keeps it and brings it with him.</param>
    public sealed record LooksAnswer(string Keys, string Text, DateTimeOffset Until);
    // signed texts, see Signed.cs: what they say counts only with a key that a root has signed
    public sealed record NewsAnswer(string Keys, string Orders);
    /// <param name="Ended">The signed words that we are no more, see Ended.cs. A city asks for them when it hears service-ended, a program when it starts.</param>
    public sealed record KeysAnswer(string World, string Keys, string[]? Ended = null);
    /// <param name="Last">When the last permission for a trip was given. This, and no other time, goes into the word that both roots sign.</param>
    public sealed record EndAnswer(DateTimeOffset Last);
    public sealed record EndAsk(string World, string By);
    public sealed record ServersAnswer(string Keys, string Cities);
    public sealed record WellAnswer(bool Open, long Life, string Copy);
    public sealed record BanAsk(string Request, string Account, string Reason, DateTimeOffset? Until, string By, string? Note);
    public sealed record StaffAsk(string Account, string By);
    /// <param name="Text">The order itself, kind bulk, signed on another machine.</param>
    public sealed record BulkAsk(string Request, string Text, string By);
    /// <param name="Until">So long it does not stand in our list; left out = for good.</param>
    /// <param name="Back">It stands there again from now on.</param>
    public sealed record PlaceAsk(string Request, string Community, string By, DateTimeOffset? Until = null, bool Back = false);
    public sealed record UnbanAsk(string Request, string Account, string By);

    /// <param name="EvenCoins">He knows that his coins and things go with him.</param>
    /// <param name="Request">A number of his program for this wish. A letter that comes late once more makes no second wish.</param>
    public sealed record DeleteAsk(string Request, bool EvenCoins = false);
    /// <param name="Number">The deletion he takes back. A letter that comes late ends no newer one.</param>
    public sealed record StayAsk(string Number);
    public sealed record StaffStayAsk(string Account, string Number, string By);
    /// <param name="Number">The number of the deletion. With it he can fetch our signed last word later, when he has no account any more. Empty = he was gone already.</param>
    /// <param name="On">The day he is gone. Until then me/stay takes it back.</param>
    public sealed record DeleteAnswer(string? Number, DateTimeOffset? On);
    /// <param name="Text">Signed, kind deletion: for a city that does not hear us any more.</param>
    public sealed record DeletionAnswer(string Keys, string Text);

    // ---- the till. Coins and cents are whole numbers; order numbers are text. "Cents" = the smallest unit of the currency, whatever its name
    /// <summary>What he pays: each step of so many coins costs so many cents, and an order is a whole number of steps.</summary>
    public sealed record Price(string Currency, long Coins, long Cents, long Least, long Most);
    /// <summary>For one release: what a game buys that knows no price yet.</summary>
    public sealed record Pack(string Sku, long Coins, long Cents);
    /// <summary>A thing he may look at. Without a price, or not for sale, it is only shown.</summary>
    public sealed record Thing(string Sku, long? Coins, bool ForSale = true);
    /// <param name="NoPrice">Why he can buy no coins now, if there is no price: shop-away, buyer-locked, closed-here or no-price-here.</param>
    public sealed record WaresAnswer(Pack[] Packs, Thing[] Things, Price? Price = null, string? NoPrice = null);
    /// <param name="Request">His own number of this order: sent twice, it is one order.</param>
    /// <param name="Pack">For one release. Null = so many coins, for the price he saw in this currency.</param>
    /// <param name="Cents">The price he saw. Another one now is refused.</param>
    /// <param name="Coins">A whole number of the steps his wares name. After amount-not-allowed or price-changed: look at the wares again.</param>
    public sealed record BuyAsk(string Request, string? Pack, long Cents, long Coins = 0, string? Currency = null);
    public sealed record OrderAsk(string Order);
    /// <param name="State">asked, paid, back, failed</param>
    /// <param name="Receipt">Once the money went back, to whoever finishes the order or gives it back once more.</param>
    public sealed record OrderAnswer(string Order, string State, Receipt? Receipt = null);
    public sealed record Receipt(string Order, DateTimeOffset At, long Cents, string? Currency = null);
    /// <param name="Ends">The things that end with it, as his purse named them. Is it another list by now: look-again. Left out, nothing is compared (for one release).</param>
    public sealed record GiveBackAsk(string Order, string[]? Ends = null);
    /// <param name="Most">So many coins he saw as the price; if it costs more now, nothing happens.</param>
    public sealed record SpendAsk(string Request, string Thing, long Most);
    /// <param name="Ended">Set when this very thing ended since, because the money for it went back.</param>
    /// <param name="From">Which of his coins paid for it.</param>
    public sealed record SpendAnswer(string Id, long Coins, bool Again, DateTimeOffset? Ended, CoinsFrom? From = null);
    /// <summary>Coins he found while playing, coins we gave him, coins he paid for.</summary>
    public sealed record CoinsFrom(long Found, long Gift, long Bought);
    public sealed record PurseThing(string Id, string Thing, long Coins, DateTimeOffset Since);
    /// <param name="Hold">wish = the shop is asked to pay back; staff = a person looks at it, also at an order that ended with a word of the shop we do not know.</param>
    /// <param name="Until">So long he can give it back by himself; null = he cannot (any more).</param>
    /// <param name="Ends">The numbers of the things that end with it.</param>
    public sealed record PurseOrder(string Order, string Pack, long Coins, long Cents, string State, string? Hold, DateTimeOffset Made, DateTimeOffset? Until = null, string[]? Ends = null, Receipt? Receipt = null, string? Currency = null);
    public sealed record PurseAnswer(long Coins, long Frozen, PurseThing[] Things, PurseOrder[] Orders, WaitRow[]? Waits = null, long MoreWait = 0, long? Looks = null, long Held = 0, ShareRow[]? Shares = null);
    // SHARE: several people of one community pay one thing together
    /// <param name="People">The others, as this community knows them. The one who opens it is always in it, and his coins go in with this request.</param>
    /// <param name="Most">So much the whole thing may cost at most.</param>
    public sealed record ShareOpenAsk(string Request, string Community, string Thing, long Most, string[] People);
    /// <param name="Most">The share he saw.</param>
    public sealed record ShareJoinAsk(string Request, string Id, long Most);
    /// <param name="Share">The number of what he paid, not of the purchase: said late once more, it takes out nothing that he put in since.</param>
    public sealed record ShareLeaveAsk(string Share);
    public sealed record ShareCloseAsk(string Id);
    /// <summary>What the door makes of <see cref="ShareOpenAsk"/> for the till.</summary>
    public sealed record TillShareAsk(string Request, string Place, string Thing, long Most, string[] Accounts);
    /// <param name="State">open, whole, void (never came to be) or ended (the coins of one of them went back)</param>
    /// <param name="Mine">He opened it.</param>
    /// <param name="Share">The number of what he paid; null = he has not.</param>
    public sealed record ShareRow(string Id, string Community, string Thing, long Coins, string State, DateTimeOffset Until, bool Mine, string? Share, ShareWho[] Who);
    /// <param name="Who">As this community knows him; null = he is gone. Never the number of an account (between till and door it is one).</param>
    public sealed record ShareWho(string? Who, long Coins, bool Paid, bool You);
    /// <summary>News he has not seen yet (TILL-21). The coins count already.</summary>
    /// <param name="Why">gift, found, share = his coins came back from a common purchase, or back = an order went back that he did not give back himself.</param>
    /// <param name="Ended">The things that ended with it.</param>
    public sealed record WaitRow(string No, string Why, long Coins, string[] Ended, DateTimeOffset At);
    public sealed record SeenAsk(string[] Nos);
    /// <summary>The door asks the till what was taken back after this number (OUT).</summary>
    public sealed record OutAsk(long After);
    /// <param name="Looks">Statements with a lower number of looks name something he has no more.</param>
    public sealed record OutRow(long N, string Account, long Looks);
    public sealed record OutAnswer(OutRow[] Rows);
    public sealed record GiftAsk(string Request, string Account, long Coins, string By, string Reason);
    /// <summary>The door asks the till: these coins he found.</summary>
    /// <param name="Reason">What for, and the day: visit:2026-12-24. The same reason counts once.</param>
    public sealed record FoundAsk(string Reason, long Coins);
    public sealed record StaffOrderAsk(string Request, string Order, string By);
    /// <param name="Back">The cents that had gone back when he looked.</param>
    /// <param name="Doubts">The odd words he saw and has judged.</param>
    public sealed record ReleaseAsk(string Request, string Order, long Back, string By, string[]? Doubts = null);
    public sealed record LetAsk(string Request, string By);
    public sealed record SalesAsk(string Request, [property: JsonRequired] bool Open, string By);
    /// <param name="Doubts">What the shop said that cannot be true, and nobody has judged.</param>
    /// <param name="Said">Why money of it went back, in the shop's own word.</param>
    public sealed record HeldLot(string Order, string Account, string Hold, string? Why, long Size, long Cents, long BackCents, int Asks, string[] Doubts, string? Said = null, string? Currency = null);
    public sealed record StrangeWord(string Order, string Said, DateTimeOffset At);
    /// <param name="Stuck">The shop shows not everything that happened at this moment.</param>
    /// <param name="Nameless">Things somebody has that our list does not know (any more).</param>
    /// <param name="Prices">The number of the price table in force.</param>
    /// <param name="Shut">What staff have shut, each by itself (TILL-24).</param>
    /// <param name="PricesMissing">A table we sold by is not there (after a restore): put it in again.</param>
    public sealed record TillAnswer(DateTimeOffset? SalesUntil, string? Why, long Waiting, HeldLot[] Held, StrangeWord[] Strange, DateTimeOffset? Stuck = null, string[]? Nameless = null, BackRow[]? Backs = null, long? Prices = null, bool? PricesMissing = null, ShutRow[]? Shut = null, DateTimeOffset? Unheard = null);
    public sealed record ShutRow(string What, string Name, string By, string Reason, DateTimeOffset At);
    /// <param name="What">way (Name: coins) or country (Name: two letters).</param>
    public sealed record ShutAsk(string Request, string What, string Name, [property: JsonRequired] bool Shut, string By, string Reason);
    /// <param name="Month">2026-12, by the clock of the shop, in UTC.</param>
    public sealed record SumsAsk(string Month);
    /// <summary>First our books, then the shop's report. Tax is a part of Charged. Back = went back since, of the money of this month.</summary>
    /// <param name="Which">Orders in which the two differ, 50 at most.</param>
    public sealed record SumRow(string Country, string Currency, long Charged, long Tax, long Back, long ShopCharged, long ShopTax, long ShopBack, string[] Which);
    /// <param name="Read">So far the shop's report is read. What is newer than that may differ for a minute.</param>
    public sealed record SumsAnswer(string Month, DateTimeOffset? Read, SumRow[] Rows);
    /// <summary>Money that went back, and why. Locks = its owner cannot buy until a person has looked.</summary>
    public sealed record BackRow(string Order, string Account, string? Why, bool Locks, DateTimeOffset? At);
    public sealed record UnlockAsk(string Request, string Order, string[] Why, string By);

    /// <summary>A closed list: no order names money, goods, rights or land. What a city does not know it passes over.</summary>
    public static class NewsKinds { public const string Banned = "banned", Unbanned = "unbanned", Gone = "gone", Locked = "locked", Stays = "deletion-cancelled",
        FileBack = "file-called-back", Build = "build-dangerous", Place = "lost-place", LooksChanged = "looks-changed"; }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(No)), JsonSerializable(typeof(Yes)), JsonSerializable(typeof(ChallengeAnswer)), JsonSerializable(typeof(TokenAnswer))]
    [JsonSerializable(typeof(MeAnswer)), JsonSerializable(typeof(RegisterAsk)), JsonSerializable(typeof(RegisterAnswer)), JsonSerializable(typeof(CommunityAsk))]
    [JsonSerializable(typeof(NewKeyAsk)), JsonSerializable(typeof(NewKeyAnswer)), JsonSerializable(typeof(PassAsk)), JsonSerializable(typeof(PassAnswer)), JsonSerializable(typeof(AliveAsk))]
    [JsonSerializable(typeof(AliveAnswer)), JsonSerializable(typeof(NewsAnswer)), JsonSerializable(typeof(KeysAnswer)), JsonSerializable(typeof(ServersAnswer))]
    [JsonSerializable(typeof(WellAnswer)), JsonSerializable(typeof(BanAsk)), JsonSerializable(typeof(StaffAsk)), JsonSerializable(typeof(UnbanAsk))]
    [JsonSerializable(typeof(DeleteAsk)), JsonSerializable(typeof(StayAsk)), JsonSerializable(typeof(StaffStayAsk)), JsonSerializable(typeof(DeleteAnswer)), JsonSerializable(typeof(DeletionAnswer)), JsonSerializable(typeof(DeletionBody)), JsonSerializable(typeof(WaresAnswer)), JsonSerializable(typeof(BuyAsk)), JsonSerializable(typeof(OrderAsk)), JsonSerializable(typeof(OrderAnswer)), JsonSerializable(typeof(SpendAsk)), JsonSerializable(typeof(SpendAnswer))]
    [JsonSerializable(typeof(PurseAnswer)), JsonSerializable(typeof(GiftAsk)), JsonSerializable(typeof(SeenAsk)), JsonSerializable(typeof(ShareOpenAsk)), JsonSerializable(typeof(TillShareAsk)), JsonSerializable(typeof(ShareJoinAsk)), JsonSerializable(typeof(ShareLeaveAsk)), JsonSerializable(typeof(ShareCloseAsk)), JsonSerializable(typeof(ShareRow)), JsonSerializable(typeof(OutAsk)), JsonSerializable(typeof(OutAnswer)), JsonSerializable(typeof(FoundAsk)), JsonSerializable(typeof(GiveBackAsk)), JsonSerializable(typeof(StaffOrderAsk)), JsonSerializable(typeof(SalesAsk)), JsonSerializable(typeof(ShutAsk)), JsonSerializable(typeof(SumsAsk)), JsonSerializable(typeof(SumsAnswer)), JsonSerializable(typeof(LetAsk)), JsonSerializable(typeof(UnlockAsk)), JsonSerializable(typeof(ReleaseAsk)), JsonSerializable(typeof(TillAnswer))]
    [JsonSerializable(typeof(PassHead)), JsonSerializable(typeof(PassBody)), JsonSerializable(typeof(GateMemory)), JsonSerializable(typeof(KeysMemory)), JsonSerializable(typeof(KeysBody)), JsonSerializable(typeof(OrdersBody)), JsonSerializable(typeof(CitiesBody))]
    [JsonSerializable(typeof(SeatCodeAsk)), JsonSerializable(typeof(SeatCodeAnswer)), JsonSerializable(typeof(SeatAsk)), JsonSerializable(typeof(SeatLookAnswer)), JsonSerializable(typeof(SeatPassAsk)), JsonSerializable(typeof(SeatPassAnswer)), JsonSerializable(typeof(SeatBody))]
    [JsonSerializable(typeof(LooksAsk)), JsonSerializable(typeof(LooksAnswer)), JsonSerializable(typeof(LooksBody)), JsonSerializable(typeof(BulkAsk)), JsonSerializable(typeof(BulkBody)), JsonSerializable(typeof(PlaceAsk)), JsonSerializable(typeof(WordAsk)), JsonSerializable(typeof(PlayingAsk)), JsonSerializable(typeof(PlayingAnswer))]
    [JsonSerializable(typeof(EndedBody)), JsonSerializable(typeof(EndedMemory)), JsonSerializable(typeof(EndAnswer)), JsonSerializable(typeof(EndAsk))]
    [JsonSerializable(typeof(LeaveAsk)), JsonSerializable(typeof(ReturnAsk)), JsonSerializable(typeof(CallAnswer)), JsonSerializable(typeof(ReserveAsk)), JsonSerializable(typeof(WorkAsk)), JsonSerializable(typeof(WorkAnswer))]
    [JsonSerializable(typeof(DoneAsk)), JsonSerializable(typeof(PermissionAsk)), JsonSerializable(typeof(PermissionAnswer)), JsonSerializable(typeof(KnowAsk)), JsonSerializable(typeof(KnowAnswer)), JsonSerializable(typeof(KnowBody)), JsonSerializable(typeof(KnowPartAsk)), JsonSerializable(typeof(KnowPart)), JsonSerializable(typeof(CallHomeAsk)), JsonSerializable(typeof(StaysAnswer))]
    public sealed partial class Json : JsonSerializerContext { }
}

namespace System.Runtime.CompilerServices
{
#if NETSTANDARD2_1
    internal static class IsExternalInit { }
#endif
}
