using Online.Contract;
using Online.Shell;

namespace Online.Travel;

// What the journal keeps of the trips. The same functions make it true at once and after a restore.
/// <param name="Number">The number the call asks for: one higher than before.</param>
/// <param name="AsHome">The number his home knows him by; AsGuest the one of the other community.</param>
public sealed record Mover1(Guid Home, Guid Account, long Number, Guid AsHome, Guid AsGuest);
/// <param name="Over">Named in the call, but passed over: he does not stand there under that number any more, or an older life may still use him (TRIP-5).</param>
public sealed record TripEntry(Guid By, Guid Call, string Kind, Guid Other, bool Yes, string? Why, Mover1[] People, Mover1[]? Over = null, Turned1[]? Turned = null, DateTimeOffset? Asked = null);
/// <summary>Whom the target does not let in, and its word for the reason.</summary>
public sealed record Turned1(Guid Account, string Why);
/// <summary>His number in a community he has never visited, made for a trip.</summary>
public sealed record NumberEntry(Guid Community, Guid Account, Guid Person);
public sealed record Back1(Guid Home, Guid Account, long Number);
/// <summary>We bring people home: Number is the new one.</summary>
public sealed record HomeEntry(Back1[] People, string Why);
public sealed record RecallEntry(Guid Home, Guid Account, long Number);
public sealed record EndEntry(DateTimeOffset Last, string By);
public sealed record LifeEntry(Guid Community, Guid Life, Guid? Before);

public sealed record WordEntry(Guid Community, Guid Life, long N, long Change, string Sum);

public sealed record World(Guid Community, Guid? Life, int Lives, DateTimeOffset? Given, DateTimeOffset? Older)
{
    /// <summary>TRIP-9: until then an older life of it may still use its guests.</summary>
    public DateTimeOffset? OlderUntil(DateTimeOffset now) => Older + Trips.Stay is { } u && u > now ? u : null;
}
public sealed record Place1(Guid Home, Guid Account, Guid At, long Number, Guid? Call, DateTimeOffset? Since, bool Named, DateTimeOffset? KeepUntil, bool Recalled)
{
    public bool Away => At != Home;
    /// <summary>TRIP-8: then he is home, whatever anybody says.</summary>
    public DateTimeOffset? Until => Away ? Since + Trips.Stay is var u && KeepUntil > u ? KeepUntil : Since + Trips.Stay : null;
}
public sealed record Call1(Guid By, Guid Id, string Kind, Guid Target, int Size, string State, string? Why, DateTimeOffset Asked);

public sealed partial class Trips
{
    const string Worlds = "select community, life, lives, given, older from travel.world";
    const string People = "select p.home, p.account, p.at, p.number, p.call, p.since, p.named, p.keep_until as keepuntil, p.recalled from travel.person p";
    const string Calls = "select by, id, kind, target, size, state, why, asked from travel.call";
    /// <summary>His time is over (TRIP-8).</summary>
    const string Over = "(p.at <> p.home and greatest(p.since + interval '2 hours', p.keep_until) <= @Now)";

    // ---------------------------------------------------------------- what the entries do, now and in a replay

    async Task Set(Tx t, TripEntry e)
    {
        await t.Do("insert into travel.call (by, id, kind, target, size, state, asked) values (@By, @Call, @Kind, @Other, @Size, 'open', @Asked) on conflict do nothing", new { e.By, e.Call, e.Kind, e.Other, Size = e.People.Length + (e.Over?.Length ?? 0), Asked = e.Asked ?? t.Now });
        await t.Do("update travel.call set state = @state, why = @Why, home_done = kind = 'return', target_done = kind = 'return' or not @Yes where by = @By and id = @Call", new { state = e.Yes ? "yes" : "no", e.Why, e.Yes, e.By, e.Call });
        foreach (var p in e.People.Concat(e.Over ?? []))
        {
            await Here(t, p.Home, p.Account);
            await t.Do("insert into travel.call_person (by, id, home, account, number) values (@By, @Call, @Home, @Account, @Number) on conflict do nothing", new { e.By, e.Call, p.Home, p.Account, p.Number });
            if (e.Turned?.FirstOrDefault(x => x.Account == p.Account) is { } turned) await t.Do("update travel.call_person set why = @Why where by = @By and id = @Call and account = @Account", new { turned.Why, e.By, e.Call, p.Account });
            if (t.Replaying) { await passes.Keep(t, p.Home, p.Account, p.AsHome); await passes.Keep(t, p.Home == e.By ? e.Other : e.By, p.Account, p.AsGuest); }
            if (e.Over?.Contains(p) == true) continue;
            // a no raises the number too, for the one who asked and has him: he has written it down already (TRIP-2)
            if (!e.Yes) await t.Do("update travel.person set number = @Number where home = @Home and account = @Account and at = @By and number = @Number - 1", new { p.Number, p.Home, p.Account, e.By });
            else if (e.Kind == "leave") await t.Do("update travel.person set at = @Other, number = @Number, call = @Call, since = @Now, named = false, keep_until = null, recalled = false, told = true where home = @Home and account = @Account and number < @Number", new { e.Other, p.Number, e.Call, t.Now, p.Home, p.Account });
            else await Home(t, new(p.Home, p.Account, p.Number));
        }
    }
    static Task Here(Tx t, Guid home, Guid account) => t.Do("insert into travel.person (home, account, at) values (@home, @account, @home) on conflict do nothing", new { home, account });
    static Task<int> Home(Tx t, Back1 p) => t.Do("update travel.person set at = home, number = @Number, call = null, since = null, named = false, keep_until = null, recalled = false, told = false where home = @Home and account = @Account and number < @Number", p);
    static Task Recall(Tx t, RecallEntry e) => t.Do("update travel.person set recalled = true, keep_until = null where home = @Home and account = @Account and number = @Number and at <> home", e);
    static async Task SetLife(Tx t, LifeEntry e)
    {
        await t.Do("insert into travel.world (community) values (@Community) on conflict do nothing", e);
        // its first life: no older one can still be using anybody
        if (e.Before == null && await t.Do("update travel.world set life = @Life where community = @Community and life is null and lives = 1", e) == 1) return;
        await t.Do("insert into travel.life (community, life) select @Community, x from (select life from travel.world where community = @Community union select @Before) as o(x) where x is not null and x <> @Life on conflict do nothing", e);
        await t.Do("update travel.world set life = @Life, lives = lives + 1, older = greatest(older, given), given = null where community = @Community and life is distinct from @Life", e);
        await t.Do("update travel.call set old = true where by = @Community and not home_done and not old", e);
    }
    static Task SetEnd(Tx t, EndEntry e) => t.Do("update travel.centre set ended = coalesce(ended, @Now), last = coalesce(last, @Last)", new { t.Now, e.Last });
    /// <summary>END-4: from now on no permission and no departure, for good; what brings people home still works. It waits for every permission that is being given, and only then looks at the clock: so the time it says is later than all of them.</summary>
    public static async Task<EndAnswer> End(Tx t, string by, TimeSpan ahead)
    {
        if (await t.One<DateTimeOffset?>("select last from travel.centre for update") is { } last) return new(last);
        await t.OneClock(ahead); return await Write(t, new(DateTimeOffset.FromUnixTimeSeconds(t.Now.ToUnixTimeSeconds() + 1), by));
    }
    static async Task<EndAnswer> Write(Tx t, EndEntry e) { await t.Journal("end", e); await SetEnd(t, e); return new(e.Last); }
    /// <summary>Both roots have signed that we ended then. Is it what we know? Only if our journal was lost we learn it from them: else somebody signed too early, and permissions were given since.</summary>
    public static async Task<DateTimeOffset?> Ended(Tx t, DateTimeOffset word)
    {
        if (await EndedAt(t) is { } known) return known;
        return await t.One<bool>("select last is null and shut is not null from travel.centre for update") ? (await Write(t, new(word, "both roots"))).Last : await EndedAt(t);
    }
    static async Task Goes(Tx t) { if (await EndedAt(t) != null) throw new Refuse(Refusals.ServiceEnded, 410); }
    public static Task<DateTimeOffset?> EndedAt(Tx t) => t.One<DateTimeOffset?>("select last from travel.centre");
    public async Task Again(Tx t, Entry a, Func<Type, object> of)
    {
        switch (a.Kind)
        {
            case "trip": await Set(t, (TripEntry)of(typeof(TripEntry))); break;
            case "home": foreach (var p in ((HomeEntry)of(typeof(HomeEntry))).People) { await Here(t, p.Home, p.Account); await Home(t, p); } break;
            case "number": { var n = (NumberEntry)of(typeof(NumberEntry)); await passes.Keep(t, n.Community, n.Account, n.Person); break; }
            case "recall": await Recall(t, (RecallEntry)of(typeof(RecallEntry))); break;
            case "end": await SetEnd(t, (EndEntry)of(typeof(EndEntry))); break;
            case "word": await SetWord(t, (WordEntry)of(typeof(WordEntry))); break;
            case "life": await SetLife(t, (LifeEntry)of(typeof(LifeEntry))); break;
        }
    }
    /// <summary>Nothing of him stays. He may still sleep somewhere as a guest: the news "gone" tell that community.</summary>
    public async Task Forget(Tx t, Guid account)
    {
        var where = await t.Many<Guid>("select home from travel.person where account = @account union select at from travel.person where account = @account union select by from travel.call_person where account = @account union select c.target from travel.call c join travel.call_person p on p.by = c.by and p.id = c.id where p.account = @account", new { account });
        await Lock(t, where);
        await t.Do("delete from travel.call_person where account = @account", new { account }); await t.Do("delete from travel.person where account = @account", new { account });
    }

    // ---------------------------------------------------------------- time

    /// <summary>Which PostgreSQL this is: one that was put back was started anew.</summary>
    const string Now1 = "extract(epoch from pg_postmaster_start_time())::text || ' ' || (select oid from pg_database where datname = current_database())";
    /// <summary>Every act begins here. While our own time is in doubt nobody gets an answer (TRIP-10). Held until the commit, so that "everything counts as given now" waits for it or it for that.</summary>
    static async Task Steady(Tx t)
    {
        var (seen, home, shut, here) = await t.One<(DateTimeOffset? Seen, string? Home, DateTimeOffset? Shut, string Here)>($"select seen, home, shut, {Now1} from travel.centre for key share");
        if (shut != null) throw new Refuse(Refusals.TripsShut, 503) { RetryAfter = 600 };
        if (home != here || Doubt(t, seen)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    }
    /// <summary>What a sign of life says about trips.</summary>
    public static async Task<bool> Works(Tx t)
    {
        var (seen, home, shut, here) = await t.One<(DateTimeOffset? Seen, string? Home, DateTimeOffset? Shut, string Here)>($"select seen, home, shut, {Now1} from travel.centre"); return shut == null && home == here && !Doubt(t, seen);
    }
    static bool Doubt(Tx t, DateTimeOffset? seen) => seen is not { } s || t.Now < s.AddSeconds(-5) || t.Now > s + MostAway;
    /// <summary>Every few seconds, in each copy: we are here. After a gap, a jump of the clock or another database everything counts as given now.</summary>
    /// <param name="jumped">This program saw its clock jump.</param>
    public async Task<bool> Pulse(Tx t, bool jumped)
    {
        var (seen, home, here) = await t.One<(DateTimeOffset? Seen, string? Home, string Here)>($"select seen, home, {Now1} from travel.centre for no key update");
        var doubt = jumped || home != here || Doubt(t, seen); if (doubt) await AllNow(t);
        await t.Do("update travel.centre set seen = case when @doubt then @Now else greatest(seen, @Now) end, home = @here", new { doubt, t.Now, here }); return doubt;
    }
    /// <summary>TRIP-10: what we forgot or cannot measure any more is taken for the worst: every guest was named just now, each community got a permission just now.</summary>
    static async Task AllNow(Tx t)
    {
        await t.Do("select one from travel.centre for update");
        await t.Do("insert into travel.world (community) select home from travel.person union select at from travel.person on conflict do nothing");
        await t.Do("update travel.world set given = @Now, older = case when lives > 1 then @Now end", new { t.Now });
        await t.Do("update travel.person p set since = @Now, named = true, keep_until = case when w.lives > 1 and not p.recalled then @longer end from travel.world w where w.community = p.at and p.at <> p.home", new { t.Now, longer = t.Now + Stay + Longer });
        // how long an open call has waited nobody can say: its minute is over (TRIP-3)
        await t.Do("update travel.call set asked = @old where state = 'open'", new { old = t.Now - Silence - TimeSpan.FromSeconds(1) });
        await t.Do("update travel.centre set era = @era, shut = case when shut is not null then @Now end", new { era = t.Chance.Id(), t.Now });
    }
    /// <param name="lost">The journal was lost: nobody knows who went where since the copy. A person has to open the trips by hand.</param>
    public static async Task<string> Restored(Tx t, bool lost)
    {
        // and which life of a community is the newest nobody knows: each has to name its own again and to ask what we know
        if (lost) { await t.Do("update travel.centre set shut = @Now", new { t.Now }); await t.Do("insert into travel.world (community) select id from communities.community on conflict do nothing"); await t.Do("update travel.world set life = null, lives = lives + 1"); }
        // which answers a city has on its disk already the copy does not know: they are told again, but they accuse nobody
        await t.Do("update travel.call set old = true where not home_done and not old");
        await AllNow(t);
        return await t.One<bool>("select shut is not null from travel.centre") ? "the trips stay shut until staff open them" : $"{await t.One<long>("select count(*) from travel.person where at <> home")} people are away";
    }
}
