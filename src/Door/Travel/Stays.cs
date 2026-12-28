using System.Text.Json;
using Online.Contract;
using Online.Shell;

namespace Online.Travel;

// Permission, the player's own way home, a community that was put back, and what we do by ourselves (TRIP-5 to 10)
public sealed partial class Trips
{
    /// <summary>TRIP-6: for one hour of its own clock, from the moment it asked, a community may use the guests we name.</summary>
    public async Task<PermissionAnswer> Permission(Tx t, Guid me, PermissionAsk a)
    {
        var ids = Ids(a.Guests, MostGuests); if (a.Ran < 0 || a.HeardRan < 0 || a.Heard?.Length > 80) throw new Refuse(Refusals.BadRequest);
        var asked = a.Guests.Select(g => (Home: Id(g.Home), Person: Id(g.Person), Mover: g)).ToArray(); if (asked.Select(g => (g.Home, g.Person)).Distinct().Count() != asked.Length || asked.Any(g => g.Home == me)) throw new Refuse(Refusals.BadRequest);
        var w = await Begin(t, me, a.Life); await Goes(t); var (even, wait, stamp) = await Compare(t, a);
        var who = await passes.Who(t, me, ids); var rows = (await t.Many<Place1>(People + " where p.at = @me and p.at <> p.home order by p.home, p.account for update", new { me })).ToDictionary(p => (p.Home, p.Account));
        var (named, letGo, drop) = (new List<Mover>(), new List<Mover>(), new List<(Guid Home, Guid Account, Mover Mover)>());
        foreach (var g in asked)
        {
            var account = who.GetValueOrDefault(g.Person); var p = rows.GetValueOrDefault((g.Home, account));
            if (p == null || p.Number != g.Mover.Number) drop.Add((g.Home, account, g.Mover)); else if (p.Recalled) letGo.Add(g.Mover); else named.Add(g.Mover);
        }
        var stands = await Now(t, me, drop.Select(d => (d.Home, d.Account))); var known = stands.ToDictionary(s => (s.Home, s.Person));
        // one we know nothing about (deleted, or never a guest) is dropped under the number the community has
        var gone = drop.Select(d => known.GetValueOrDefault((d.Home.ToString(), Id(d.Mover.Person).ToString())) ?? new Stands(d.Home.ToString(), d.Mover.Person, d.Mover.Number, false)).ToArray();
        var until = w.OlderUntil(t.Now); var why = until != null ? TripWhy.OlderLifeRuns : !even ? TripWhy.ClockDiffers : null;
        if (why != null) return new(false, why, a.Ran, 0, [], [.. letGo], gone, until ?? wait, stamp, gate.Life);
        await t.Do("update travel.world set given = @Now where community = @me", new { t.Now, me });
        await t.Do("update travel.person p set since = @Now, named = true, keep_until = null from unnest(@homes, @accounts) as n(home, account) where p.home = n.home and p.account = n.account and p.at = @me",
            new { t.Now, me, homes = named.Select(n => Id(n.Home)).ToArray(), accounts = named.Select(n => who[Id(n.Person)]).ToArray() });
        return new(true, null, a.Ran, (int)Hour.TotalSeconds, [.. named], [.. letGo], gone, null, stamp, gate.Life);
    }
    /// <summary>TRIP-7: how far its running clock came since it heard a stamp of ours, beside the time since we gave it. A letter that was long on its way makes the clock look slower, never faster.</summary>
    static async Task<(bool Even, DateTimeOffset? Wait, string Stamp)> Compare(Tx t, PermissionAsk a)
    {
        var era = await t.One<Guid>("select era from travel.centre"); var stamp = $"{era:N}.{t.Now.ToUnixTimeMilliseconds()}";
        var p = a.Heard?.Split('.') ?? []; if (p.Length != 2 || p[0] != era.ToString("N") || !long.TryParse(p[1], out var given)) return (false, t.Now + Silence, stamp);
        var now = t.Now.ToUnixTimeMilliseconds(); if (given > now || given < now - (long)Stay.TotalMilliseconds) return (false, t.Now + Silence, stamp);
        var ours = now - given; double theirs = (double)a.Ran - a.HeardRan; if (ours < Silence.TotalMilliseconds) return (false, t.Now + Silence - TimeSpan.FromMilliseconds(ours), stamp);
        return theirs >= ours * 3.0 / 4 && theirs <= ours * 4.0 / 3 ? (true, null, stamp) : (false, t.Now + Silence, stamp);
    }

    /// <summary>TRIP-9: the community was put back from a copy, or has lost everything. It has named its new life itself; we confirm it and say what we know.</summary>
    public async Task<KnowAnswer> Know(Tx t, Guid me, KnowAsk a)
    {
        var life = Id(a.Life); Guid? before = a.Before == null ? null : Id(a.Before); if (life == Guid.Empty || life == before) throw new Refuse(Refusals.BadRequest); await Steady(t);
        // whoever stands in an open call of the older life is held before the community, as everywhere
        Task<List<Guid>> Waiting() => t.Many<Guid>("select distinct p.account from travel.call c join travel.call_person p on p.by = c.by and p.id = c.id where c.by = @me and c.state = 'open'", new { me });
        var held = await Waiting(); await accounts.Share(t, held); await Lock(t, [me]); if ((await Waiting()).Except(held).Any()) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 1 }; var now = await t.One<Guid?>("select life from travel.world where community = @me", new { me });
        if (life != now)
        {
            // a life that is over, or a question that a newer one has overtaken, makes none
            if (now != null && before != now || await t.One<bool>("select exists (select from travel.life where community = @me and life = @life)", new { me, life })) throw new Refuse(Refusals.OldLife, 409) { Life = now?.ToString() };
            await BringHome(t, "p.home = @me or p.at = @me", new { me, t.Now });
            // what the older life has asked and nobody has decided would surprise the new one
            foreach (var c in await t.Many<Call1>(Calls + " where by = @me and state = 'open' order by id", new { me })) await Decide(t, c, TripWhy.PutBack);
            var e = new LifeEntry(me, life, before); await t.Journal("life", e); await SetLife(t, e);
            // its guests stay as long as the older life must be silent, and a little longer
            await t.Do("update travel.person p set keep_until = w.older + @more from travel.world w where w.community = @me and p.at = @me and p.at <> p.home and not p.recalled and w.older + @more > @Now", new { me, t.Now, more = Stay + Longer });
        }
        await BringHome(t, "p.home = @me or p.at = @me", new { me, t.Now });
        var w = (await t.One<World>(Worlds + " where community = @me", new { me }))!;
        // all in one question: somebody may bring people home at this moment, and two questions would see two moments
        var all = await t.Many<Place1>(People + " where p.home = @me or p.at = @me order by p.home, p.account", new { me }); var names = await passes.As(t, me, [.. all.Select(p => p.Account).Distinct()]); all.RemoveAll(p => !names.ContainsKey(p.Account));
        var own = all.Where(p => p.Home == me).Select(p => new Stands(me.ToString(), names[p.Account].ToString(), p.Number, p.At == me)).ToArray();
        var whole = JsonSerializer.SerializeToUtf8Bytes(new KnowBody(own, all.Where(p => p.Home != me).Select(g => new Guest(g.Home.ToString(), g.Call.ToString()!, names[g.Account].ToString(), g.Number)).ToArray()), Json.Default.KnowBody);
        var revision = t.Chance.Id(); var parts = whole.Chunk(PartBytes).ToArray();
        await t.Do("delete from travel.known where community = @me or made < @old", new { me, old = t.Now - TimeSpan.FromDays(1) });
        for (var n = 0; n < parts.Length; n++) await t.Do("insert into travel.known (community, revision, part, body, made) values (@me, @revision, @n, @body, @Now)", new { me, revision, n, body = parts[n], t.Now });
        return new(life.ToString(), revision.ToString(), parts.Length, whole.Length, KnowAnswer.SumOf(whole), w.OlderUntil(t.Now), gate.Life, await Last(t, me) is { } l ? new(l.Life.ToString(), l.N, l.Change, l.Sum) : null);
    }
    /// <summary>In the letter it is a third longer: at most 1 MB.</summary>
    const int PartBytes = 750_000;
    public async Task<KnowPart> Part(Tx t, Guid me, KnowPartAsk a)
    {
        var w = await t.One<World>(Worlds + " where community = @me", new { me }); await Speaks(t, me, a.Life, w?.Life, w?.Lives ?? 1);
        var body = await t.One<byte[]>("select body from travel.known where community = @me and revision = @revision and part = @Part", new { me, revision = Id(a.Revision), a.Part }) ?? throw new Refuse(Refusals.NoSuchRevision, 404);
        return new(a.Revision, a.Part, Paper.Text(body));
    }

    /// <summary>TRIP-5: he calls home himself. From now on no permission names him; when the last one is over he is home, whatever the other community does.</summary>
    public async Task<StaysAnswer> CallHome(Tx t, Guid account, CallHomeAsk a)
    {
        var home = Id(a.Home); await Steady(t); await BringHome(t, "p.account = @account", new { account, t.Now });
        if (await t.One<Place1>(People + " where p.home = @home and p.account = @account and p.at <> p.home and p.number = @Number for update", new { home, account, a.Number }) is { Recalled: false })
        { var e = new RecallEntry(home, account, a.Number); await t.Journal("recall", e); await Recall(t, e); }
        return await Stays(t, account);
    }
    public async Task<StaysAnswer> Where(Tx t, Guid account) { await Steady(t); await BringHome(t, "p.account = @account", new { account, t.Now }); return await Stays(t, account); }
    static async Task<StaysAnswer> Stays(Tx t, Guid account) => new((await t.Many<Place1>(People + " where p.account = @account and p.at <> p.home order by p.home", new { account }))
        .Select(p => new Stay(p.Home.ToString(), p.At.ToString(), p.Number, p.Recalled, p.Until)).ToArray(),
        (await t.Many<(Guid By, Guid Id, Guid Target, string Why, DateTimeOffset Asked)>("select c.by, c.id, c.target, p.why, c.asked from travel.call_person p join travel.call c on c.by = p.by and c.id = p.id where p.account = @account and p.why is not null order by c.asked desc, c.id limit 10", new { account }))
        .Select(x => new TurnedAway(x.By.ToString(), x.Id.ToString(), x.Target.ToString(), x.Why, x.Asked)).ToArray());

    /// <summary>By ourselves, every few seconds: whoever's time is over is home, and a target that says nothing has said no. False = something is left to do.</summary>
    public async Task<bool> Round(Tx t)
    {
        await Steady(t);
        // committed before the next: whoever holds people takes no account or community after them
        if (await Batch(t, "true", new { t.Now })) return false;
        // one after the other, each with its communities held
        if (await t.One<Call1>(Calls + " where state = 'open' and asked < @old order by asked limit 1", new { old = t.Now - Silence }) is not { } c) return true;
        await accounts.Share(t, (await Of(t, c.By, c.Id)).Select(p => p.Account)); await Lock(t, [c.By, c.Target]);
        if (await Find(t, c.By, c.Id) is { State: "open" } still) await Decide(t, still, await EndedAt(t) != null ? TripWhy.ServiceEnded : TripWhy.NoAnswer); return false;
    }
    /// <summary>After a lost journal a person has looked and says that trips may go on.</summary>
    public static async Task<Yes> Reopen(Tx t)
    {
        // somebody of whom we know nothing may still be used where he was, as long as the last permission of before lasts
        var (seen, shut) = await t.One<(DateTimeOffset? Seen, DateTimeOffset? Shut)>("select seen, shut from travel.centre for update"); if (Doubt(t, seen)) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
        if (shut is { } since && since + Stay > t.Now) throw new Refuse(Refusals.TooEarly, 409) { Until = since + Stay };
        await t.Do("update travel.centre set shut = null"); return new();
    }

    // ---------------------------------------------------------------- the hourly word (WORD)

    const long MostAhead = 1_000_000;                          // more than a hundred years of words. A broken number must not use up all of them
    static Task<WordEntry?> Last(Tx t, Guid me) => t.One<WordEntry?>("select community, life, n, change, sum from travel.word where community = @me", new { me });
    static Task SetWord(Tx t, WordEntry e) => t.Do("""
        insert into travel.word (community, n, life, change, sum, at, entry) values (@Community, @N, @Life, @Change, @Sum, @Now, @Entry)
        on conflict (community) do update set n = @N, life = @Life, change = @Change, sum = @Sum, at = @Now, entry = @Entry where word.n < @N
        """, new { e.Community, e.N, e.Life, e.Change, e.Sum, t.Now, t.Entry });
    /// <summary>The same word again is the same yes. Another word under a number we have, a lower number, or an earlier or another state of the same life: its disk was put back.</summary>
    public async Task<Yes> Word(Tx t, Guid me, WordAsk a)
    {
        if (a.Number < 1 || a.Change < 0 || a.Sum is not { Length: > 0 and <= 64 } || !a.Sum.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_')) throw new Refuse(Refusals.BadRequest);
        await Begin(t, me, a.Life); var e = new WordEntry(me, Id(a.Life), a.Number, a.Change, a.Sum); var had = await Last(t, me);
        if (e.N > (had?.N ?? 0) + MostAhead) throw new Refuse(Refusals.BadRequest);
        if (had != null)
        {
            var (at, entry) = await t.One<(DateTimeOffset, Guid)>("select at, entry from travel.word where community = @me", new { me });
            if (had == e) { t.Replays(entry); return new(); }        // the first yes may have been lost because the journal was away: this one waits for the same line
            if (e.N <= had.N || e.Life == had.Life && (e.Change < had.Change || e.Change == had.Change && e.Sum != had.Sum)) throw new Refuse(Refusals.SetBack, 409);
            // each new one is a line in the journal for ever
            if ((t.Now - at).Duration() < TimeSpan.FromSeconds(set.WordSeconds)) throw new Refuse(Refusals.SlowDown, 429) { RetryAfter = set.WordSeconds };
        }
        await t.Journal("word", e); await SetWord(t, e); return new();
    }
}
