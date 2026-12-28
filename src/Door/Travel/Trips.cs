using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Travel;

/// <summary>Leaving, making room, going home (TRIP-1 to 5). Every act holds first the accounts, then the communities in the order of their numbers, then the people.</summary>
public sealed partial class Trips(Accounts accounts, Places places, Passes passes, Gate gate, DoorSettings set)
{
    public const int MostTogether = 16, MostGuests = 1000;
    /// <summary>A permission lasts an hour of the community's clock. That clock may be a third slower than ours, and an hour then lasts 80 minutes; so after two nobody uses it.</summary>
    public static readonly TimeSpan Hour = TimeSpan.FromHours(1), Stay = TimeSpan.FromHours(2), Longer = TimeSpan.FromMinutes(10), MostAway = TimeSpan.FromMinutes(10), Silence = TimeSpan.FromSeconds(60);

    static Guid Id(string? s) => Guid.TryParse(s, out var g) ? g : throw new Refuse(Refusals.BadRequest);
    static Guid[] Ids(Mover[]? people, int most, int least = 0)
    {
        if (people == null || people.Length < least || people.Length > most || people.Any(p => p == null || p.Number < 0)) throw new Refuse(Refusals.BadRequest);
        return people.Select(p => Id(p.Person)).ToArray();
    }
    static async Task Lock(Tx t, IEnumerable<Guid> communities)
    {
        var ids = communities.Distinct().ToArray();
        // only what exists: a caller can invent any number of others
        await t.Do("insert into travel.world (community) select id from communities.community where id = any(@ids) order by id on conflict do nothing", new { ids });
        await t.Do("select 1 from travel.world where community = any(@ids) order by community for update", new { ids });
    }
    /// <summary>Only its newest life counts (TRIP-9). The first one we hear from a community is its first.</summary>
    static async Task Speaks(Tx t, Guid me, string life, Guid? now, int lives)
    {
        var said = Id(life);
        if (now == null && lives == 1 && said != Guid.Empty)
        {
            // held and looked at again: two lives may say their first word in the same moment
            await Lock(t, [me]); (now, lives) = await t.One<(Guid?, int)>("select life, lives from travel.world where community = @me", new { me });
            if (now == null && lives == 1) { var e = new LifeEntry(me, said, null); await t.Journal("life", e); await SetLife(t, e); now = said; }
        }
        if (now != said) throw new Refuse(Refusals.OldLife, 409) { Life = now?.ToString() };
    }
    /// <summary>The start of every act of a community: our time is certain, the rows are held, it speaks with its newest life, and whoever's time is over is home.</summary>
    async Task<World> Begin(Tx t, Guid me, string life, params Guid[] others)
    {
        await Steady(t); await Lock(t, [me, .. others]);
        var w = (await t.One<World>(Worlds + " where community = @me", new { me }))!;
        await Speaks(t, me, life, w.Life, w.Lives);
        await BringHome(t, "p.home = any(@who) or p.at = any(@who)", new { who = others.Append(me).ToArray(), t.Now }); return w;
    }
    /// <summary>TRIP-8: two hours after the last word that he may be used there, a guest is home.</summary>
    static async Task BringHome(Tx t, string which, object with) { while (await Batch(t, which, with)) { } }
    static async Task<bool> Batch(Tx t, string which, object with)
    {
        var back = await t.Many<Place1>($"{People} where {Over} and ({which}) order by p.home, p.account limit 500 for update", with);
        if (back.Count > 0) await SendHome(t, back, "time-over"); return back.Count > 0;
    }
    static async Task SendHome(Tx t, IEnumerable<Place1> who, string why)
    {
        var e = new HomeEntry(who.Select(p => new Back1(p.Home, p.Account, p.Number + 1)).ToArray(), why); await t.Journal("home", e); foreach (var p in e.People) await Home(t, p);
    }

    Task<Call1?> Find(Tx t, Guid by, Guid id) => t.One<Call1>(Calls + " where by = @by and id = @id", new { by, id });
    static Task<List<(Guid Home, Guid Account, long Number)>> Of(Tx t, Guid by, Guid id) =>
        t.Many<(Guid, Guid, long)>("select home, account, number from travel.call_person where by = @by and id = @id order by home, account", new { by, id });
    /// <summary>What we say about a call, and where its people are now. For open, yes and no alike the same function, so a late second question hears the same (TRIP-2).</summary>
    async Task<CallAnswer> Say(Tx t, Guid me, Call1 c) => new(c.Id.ToString(), c.State, c.Why, await Now(t, me, (await Of(t, c.By, c.Id)).Select(p => (p.Home, p.Account))), gate.Life, c.Why == TripWhy.NotWelcome ? await Turned(t, me, c) : null);
    async Task<string[]> Turned(Tx t, Guid me, Call1 c)
    {
        var who = await t.Many<Guid>("select account from travel.call_person where by = @By and id = @Id and why is not null order by account", c); return (await passes.As(t, me, [.. who])).Values.Select(p => p.ToString()).ToArray();
    }
    async Task<Stands[]> Now(Tx t, Guid me, IEnumerable<(Guid Home, Guid Account)> who)
    {
        var ask = who.ToArray(); var names = await passes.As(t, me, ask.Select(a => a.Account).ToArray());
        var rows = await t.Many<Place1>(People + " join unnest(@homes, @accounts) as a(home, account) on p.home = a.home and p.account = a.account order by p.home, p.account", new { homes = ask.Select(a => a.Home).ToArray(), accounts = ask.Select(a => a.Account).ToArray() });
        return rows.Where(p => names.ContainsKey(p.Account)).Select(p => new Stands(p.Home.ToString(), names[p.Account].ToString(), p.Number, p.At == me)).ToArray();
    }

    /// <summary>TRIP-2: decided once, for good, and in the journal. Whoever travels keeps his number through a restore, like one who pays.</summary>
    async Task<Call1> Decide(Tx t, Call1 c, string? no, HashSet<Guid>? over = null, Turned1[]? turned = null)
    {
        var people = await Of(t, c.By, c.Id); var all = people.Select(p => p.Account).ToArray();
        var (mine, theirs) = (await passes.As(t, c.By, all), await passes.As(t, c.Target, all)); var leaves = c.Kind == "leave";
        // a "no" at once may come before he has a number there; an empty one says so
        var named = people.Select(p => new Mover1(p.Home, p.Account, p.Number, (leaves ? mine : theirs).GetValueOrDefault(p.Account), (leaves ? theirs : mine).GetValueOrDefault(p.Account))).ToLookup(p => over?.Contains(p.Account) == true);
        var e = new TripEntry(c.By, c.Id, c.Kind, c.Target, no == null, no, named[false].ToArray(), over == null ? null : named[true].ToArray(), turned, c.Asked);
        foreach (var a in all) await accounts.Lasts(t, a);
        await t.Journal("trip", e); await Set(t, e); return (await Find(t, c.By, c.Id))!;
    }
    static async Task Open(Tx t, Guid by, Guid id, string kind, Guid target, IEnumerable<(Guid Home, Guid Account, long Number)> people, int size)
    {
        await t.Do("insert into travel.call (by, id, kind, target, size, state, asked) values (@by, @id, @kind, @target, @size, 'open', @Now)", new { by, id, kind, target, size, t.Now });
        foreach (var p in people) await t.Do("insert into travel.call_person (by, id, home, account, number) values (@by, @id, @Home, @Account, @Number)", new { by, id, p.Home, p.Account, p.Number });
    }

    /// <summary>A group wants to leave its home. A plain "no" at once where the target need not be asked; else it stays open until the target has written places down.</summary>
    public async Task<CallAnswer> Leave(Tx t, Guid me, LeaveAsk a)
    {
        var (id, to) = (Id(a.Call), Id(a.To)); var ids = Ids(a.People, MostTogether, 1);
        if (to == me || ids.Distinct().Count() != ids.Length || a.People.Any(p => p.Home != null && Id(p.Home) != me)) throw new Refuse(Refusals.BadRequest);
        var who = await passes.Who(t, me, ids); await accounts.Share(t, who.Values);
        await Begin(t, me, a.Life, to);
        if (await Find(t, me, id) is { } had) return had.Kind == "leave" && had.Target == to ? await Say(t, me, had) : throw new Refuse(Refusals.BadRequest);
        // a second look, now that the accounts are held: somebody may have been deleted meanwhile
        who = await passes.Who(t, me, ids); var known = a.People.Where(p => who.ContainsKey(Id(p.Person))).Select(p => (Home: me, Account: who[Id(p.Person)], p.Number)).ToArray(); var all = known.Select(k => k.Account).ToArray();
        foreach (var k in known) await Here(t, me, k.Account);
        var rows = (await t.Many<Place1>(People + " where p.home = @me and p.account = any(@all) order by p.account for update", new { me, all })).ToDictionary(p => p.Account);
        // END-4: also after our end he hears a no that is written down, and nothing stays open for ever
        var no = await EndedAt(t) != null ? TripWhy.ServiceEnded : known.Length < ids.Length ? TripWhy.GoneSince
            : known.Any(k => rows[k.Account].At != me) ? TripWhy.NotHere
            : known.Any(k => rows[k.Account].Number + 1 != k.Number) ? TripWhy.OldHandOver
            : await t.One<bool>("select exists (select from travel.call c join travel.call_person p on p.by = c.by and p.id = c.id where c.state = 'open' and p.home = @me and p.account = any(@all))", new { me, all }) ? TripWhy.Busy
            : !await places.Open(t, to) ? TripWhy.NoSuchCommunity
            : !await places.SameOwner(t, me, to) ? TripWhy.OtherOwner : null;
        // TRIP-13: the target must know whom it is asked about, so whoever was never there gets his number now, for good
        // whoever is banned or leaves for good is not even asked about: the target would never hear that he may not come
        var turned = no == null ? await Barred(t, all) : []; if (turned.Length > 0) no = TripWhy.NotWelcome;
        if (no == null) foreach (var a1 in all.Order()) await NumberThere(t, to, a1);
        await Open(t, me, id, "leave", to, known, ids.Length); var c = (await Find(t, me, id))!;
        return await Say(t, me, no == null ? c : await Decide(t, c, no, turned: turned.Length > 0 ? turned : null));
    }
    /// <summary>His number in a community he may never have visited, for good: also an older copy will know it.</summary>
    public async Task NumberThere(Tx t, Guid community, Guid account) { if (await passes.Number(t, community, account) is (var person, true)) { await accounts.Lasts(t, account); await t.Journal("number", new NumberEntry(community, account, person)); } }
    async Task<Turned1[]> Barred(Tx t, Guid[] who) => [.. (await accounts.Barred(t, who)).Select(b => new Turned1(b.Key, b.Value))];
    /// <summary>TRIP-3: the target has written places down for all of them, or has none. This is where a trip is decided.</summary>
    public async Task<CallAnswer> Reserve(Tx t, Guid me, ReserveAsk a)
    {
        var (from, id) = (Id(a.From), Id(a.Call)); var unwelcome = a.NotWelcome ?? [];
        if (unwelcome.Length > MostTogether || unwelcome.Length > 0 && a.Room || unwelcome.Any(u => u?.Why is not { Length: > 0 and <= 40 } || u.Why.Any(x => x is not (>= 'a' and <= 'z' or '-')))) throw new Refuse(Refusals.BadRequest);
        await accounts.Share(t, (await Of(t, from, id)).Select(p => p.Account));
        await Begin(t, me, a.Life, from);
        if (await Find(t, from, id) is not { Kind: "leave" } c || c.Target != me) throw new Refuse(Refusals.NoSuchCall, 404);
        if (c.State != "open") return await Say(t, me, c);
        var people = await Of(t, from, id); var rows = (await t.Many<Place1>(People + " where p.home = @from and p.account = any(@all) order by p.account for update", new { from, all = people.Select(p => p.Account).ToArray() })).ToDictionary(p => p.Account);
        var names = await passes.Who(t, me, unwelcome.Select(u => Id(u.Person)).ToArray()); var turned = unwelcome.Where(u => names.TryGetValue(Id(u.Person), out var x) && rows.ContainsKey(x)).Select(u => new Turned1(names[Id(u.Person)], u.Why)).DistinctBy(u => u.Account).ToArray();
        // whoever is gone since cannot be named any more; the others still are
        if (turned.Length < unwelcome.Length && people.Count == c.Size) throw new Refuse(Refusals.BadRequest);
        if (turned.Length == 0) turned = await Barred(t, [.. people.Select(p => p.Account)]);
        var no = await EndedAt(t) != null ? TripWhy.ServiceEnded : c.Asked + Silence < t.Now ? TripWhy.NoAnswer
            : turned.Length > 0 ? TripWhy.NotWelcome
            : !a.Room ? TripWhy.OfTheTarget.Contains(a.Why) ? a.Why : TripWhy.NotAllowed
            : people.Count < c.Size || people.Any(p => !rows.ContainsKey(p.Account)) ? TripWhy.GoneSince
            : people.Any(p => rows[p.Account].At != from || rows[p.Account].Number + 1 != p.Number) ? TripWhy.OldHandOver
            : !await places.Open(t, from) ? TripWhy.NoSuchCommunity : null;
        return await Say(t, me, await Decide(t, c, no, turned: no == TripWhy.NotWelcome ? turned : null));
    }
    /// <summary>TRIP-5: a community sends guests of one home back. Nobody has to agree, and each is judged by himself: who is home already holds up nobody. The answer says where everybody is.</summary>
    public async Task<CallAnswer> Return(Tx t, Guid me, ReturnAsk a)
    {
        var id = Id(a.Call); var ids = Ids(a.People, MostTogether, 1); var home = Id(a.People[0].Home);
        if (home == me || ids.Distinct().Count() != ids.Length || a.People.Any(p => Id(p.Home) != home)) throw new Refuse(Refusals.BadRequest);
        await accounts.Share(t, (await passes.Who(t, me, ids)).Values);
        var w = await Begin(t, me, a.Life, home);
        if (await Find(t, me, id) is { } had) return had.Kind == "return" && had.Target == home ? await Say(t, me, had) : throw new Refuse(Refusals.BadRequest);
        var who = await passes.Who(t, me, ids); var known = a.People.Where(p => who.ContainsKey(Id(p.Person))).Select(p => (Home: home, Account: who[Id(p.Person)], p.Number)).ToArray();
        var rows = (await t.Many<Place1>(People + " where p.home = @home and p.account = any(@all) order by p.account for update", new { home, all = known.Select(k => k.Account).ToArray() })).ToDictionary(p => p.Account);
        // an older life of this community may still use him: its new life cannot speak for that one (TRIP-9)
        var until = w.OlderUntil(t.Now); var stand = known.Where(k => rows.TryGetValue(k.Account, out var p) && p.At == me && p.Number + 1 == k.Number).Select(k => k.Account).ToArray();
        var go = stand.Where(a => until == null || !rows[a].Named).ToArray();
        if (go.Length == 0 && stand.Length > 0) throw new Refuse(Refusals.OlderLifeRuns, 409) { Until = until };
        await Open(t, me, id, "return", home, known, ids.Length);
        return await Say(t, me, await Decide(t, (await Find(t, me, id))!, null, known.Select(k => k.Account).Except(go).ToHashSet()));
    }

    /// <summary>TRIP-11: worked out of the tables each time, so no letter can be lost.</summary>
    public async Task<WorkAnswer> Work(Tx t, Guid me, WorkAsk a)
    {
        await Steady(t); var w = await t.One<World>(Worlds + " where community = @me", new { me }); await Speaks(t, me, a.Life, w?.Life, w?.Lives ?? 1);
        await BringHome(t, "p.home = @me or p.at = @me", new { me, t.Now });
        var answers = new List<CallAnswer>(); var (reserve, come) = (new List<Arrival>(), new List<Arrival>());
        foreach (var c in await t.Many<Call1>(Calls + " where by = @me and not home_done and state <> 'open' order by asked, id limit 100", new { me })) answers.Add(await Say(t, me, c));
        foreach (var c in await t.Many<Call1>(Calls + " where target = @me and not target_done and (state = 'open' or state = 'yes' and exists (select from travel.person p where p.at = @me and p.home = by and p.call = id)) order by asked, id limit 100", new { me }))
        {
            var people = await Of(t, c.By, c.Id); var names = await passes.As(t, me, people.Select(p => p.Account).ToArray());
            var here = c.State == "open" ? null : (await t.Many<Guid>("select account from travel.person where at = @me and home = @By and call = @Id", new { me, c.By, c.Id })).ToHashSet();
            var movers = people.Where(p => names.ContainsKey(p.Account) && here?.Contains(p.Account) != false).Select(p => new Mover(names[p.Account].ToString(), p.Number, p.Home.ToString())).ToArray();
            if (movers.Length > 0) (here == null ? reserve : come).Add(new(c.By.ToString(), c.Id.ToString(), movers));
        }
        var back = await Now(t, me, (await t.Many<Place1>(People + " where p.home = @me and not p.told order by p.account limit 200", new { me })).Select(p => (p.Home, p.Account)));
        var gone = await t.Many<Place1>(People + " where p.at = @me and p.at <> p.home and p.recalled order by p.home, p.account limit 200", new { me }); var guests = await passes.As(t, me, gone.Select(p => p.Account).ToArray());
        return new([.. answers], [.. reserve], [.. come], back, gone.Where(p => guests.ContainsKey(p.Account)).Select(p => new Mover(guests[p.Account].ToString(), p.Number, p.Home.ToString())).ToArray(),
            reserve.Count > 0 || await t.One<bool>("select exists (select from travel.call where by = @me and state = 'open')", new { me }) ? 1 : 5, gate.Life,
            [.. (await t.Many<Guid>("select id from travel.call where by = @me and not home_done and not old and exists (select from travel.world where community = @me and life = @life) order by id", new { me, life = Id(a.Life) })).Select(c => c.ToString())]);
    }
    /// <summary>The community has it on its own disk. Told twice changes nothing.</summary>
    public async Task<Yes> Done(Tx t, Guid me, DoneAsk a)
    {
        if (a.Answers?.Length > 200 || a.Come?.Length > 200 || a.Come?.Any(c => c == null) == true) throw new Refuse(Refusals.BadRequest);
        var answers = (a.Answers ?? []).Select(Id).ToArray(); var backs = Ids(a.Back ?? [], 200); await Begin(t, me, a.Life);
        var come = (a.Come ?? []).Select(c => (From: Id(c.From), Id: Id(c.Call), c.Took)).ToArray(); var with = new { me, answers, froms = come.Select(c => c.From).ToArray(), ids = come.Select(c => c.Id).ToArray() };
        // the other community may say done to the same calls at this moment: all rows are held first, in one order
        await t.Do("select 1 from travel.call where by = @me and id = any(@answers) or target = @me and (by, id) in (select * from unnest(@froms, @ids)) order by by, id for update", with);
        await t.Do("update travel.call set home_done = true where by = @me and id = any(@answers) and state <> 'open'", with);
        var fresh = (await t.Many<(Guid From, Guid Id)>("update travel.call set target_done = true where target = @me and (by, id) in (select * from unnest(@froms, @ids)) and state = 'yes' and kind = 'leave' and not target_done returning by, id", with)).ToHashSet();
        // TRIP-4: the places were given back before our yes came. Nobody has used them there, so they are home at once
        var left = come.Where(c => !c.Took && fresh.Contains((c.From, c.Id))).ToArray(); var who = await passes.Who(t, me, backs);
        var rows = await t.Many<Place1>(People + " where p.home = @me and p.account = any(@own) or p.at = @me and not p.named and (p.home, p.call) in (select * from unnest(@froms, @ids)) order by p.home, p.account for update",
            new { me, own = who.Values.ToArray(), froms = left.Select(c => c.From).ToArray(), ids = left.Select(c => c.Id).ToArray() });
        foreach (var b in a.Back ?? []) if (who.TryGetValue(Id(b.Person), out var account)) await t.Do("update travel.person set told = true where home = @me and account = @account and number = @Number", new { me, account, b.Number });
        var stand = rows.Where(p => p.Home != me).ToArray(); if (stand.Length > 0) await SendHome(t, stand, "places-given-back");
        return new();
    }
}
