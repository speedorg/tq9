using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Online.Contract;
using Online.Door;
using Online.Shell;

namespace Online.Communities;

public sealed record CommunityEntry(Guid Id, Guid Owner, Guid Request, string Name, byte[] Hash, string Open, DateTimeOffset Made);
public sealed record KeyEntry(Guid Community, byte[] Hash, string? Open);

public sealed class Places(DoorSettings set, Signers signers)
{
    public const int Most = 3, ListSeconds = 5;
    public static readonly TimeSpan Silent = TimeSpan.FromSeconds(90);
    sealed record Row(Guid Id, Guid? Owner, bool Closed, byte[] Key);

    static byte[] Hash(string key) => SHA256.HashData(Encoding.ASCII.GetBytes(key));
    static string NewSecret(Chance c) => Paper.Text(c.Bytes(32));

    /// <summary>The owner is held alone, so 200 at once still count one after the other (COMM-1, 2).</summary>
    public async Task<RegisterAnswer> Register(Tx t, Caller me, RegisterAsk a)
    {
        var name = a.Name?.Trim() ?? "";
        if (name.Length is < 3 or > 40 || name.Any(char.IsControl)) throw new Refuse(Refusals.BadName);
        if (!Guid.TryParse(a.Request, out var request)) throw new Refuse(Refusals.BadRequest);
        if (!IsKey(a.Open)) throw new Refuse(Refusals.BadKey);
        if (await t.One<Guid?>("select id from communities.community where owner = @Account and request = @request", new { me.Account, request }) is { } had) return new(had.ToString(), null, true);
        if (await t.One<int>("select count(*)::int from communities.community where owner = @Account and not closed", me) >= Most) throw new Refuse(Refusals.TooMany, 409);
        var (id, key) = (t.Chance.Id(), NewSecret(t.Chance));
        var e = new CommunityEntry(id, me.Account, request, name, Hash(key), a.Open, t.Now); await t.Journal("community", e); await Set(t, e, await t.One<long>("select life from shell.gate"));
        return new(id.ToString(), key, false);
    }
    /// <summary>In the journal: a community made after the copy that was put back is still there, and its owner comes back with his number (COMM-11).</summary>
    public async Task Set(Tx t, CommunityEntry e, long life)
    {
        await t.Do("select pg_advisory_xact_lock_shared(8)");
        if (await t.Do("""
        insert into communities.community (id, owner, request, name, key_hash, key_no, open_key, news, made)
        values (@Id, @Owner, @Request, @Name, @Hash, 1, @Open, @news, @Made) on conflict do nothing
        """, new { e.Id, e.Owner, e.Request, e.Name, e.Hash, e.Open, e.Made, news = life << 32 }) == 0) return;
        // what was called back before it was made
        foreach (var id in await t.Many<Guid>("select id from communities.bulk order by made, id")) await TellAll(t, id, e.Id);
    }
    public Task Disown(Tx t, Guid owner) => t.Do("update communities.community set owner = null where owner = @owner", new { owner });
    /// <summary>TRIP: only between open communities of one owner.</summary>
    public Task<bool> SameOwner(Tx t, Guid a, Guid b) => t.One<bool>("select exists (select from communities.community a join communities.community b on b.owner = a.owner where a.id = @a and b.id = @b)", new { a, b });

    async Task<Row> Mine(Tx t, Caller me, string text)
    {
        var r = Guid.TryParse(text, out var id) ? await t.One<Row>("select id, owner, closed, key_hash as key from communities.community where id = @id for update", new { id }) : null;
        // the same answer for "not there" and "not yours": numbers of others cannot be tried out
        return r?.Owner == me.Account ? r : throw new Refuse(Refusals.NotYours, 403);
    }
    /// <summary>The same request twice makes one key; the second answer says so and shows none (COMM-3).</summary>
    public async Task<NewKeyAnswer> NewKey(Tx t, Caller me, NewKeyAsk a)
    {
        if (!Guid.TryParse(a.Request, out var request)) throw new Refuse(Refusals.BadRequest);
        if (a.Open != null && !IsKey(a.Open)) throw new Refuse(Refusals.BadKey);
        var r = await Mine(t, me, a.Community);
        if (r.Closed) throw new Refuse(Refusals.NotYours, 403);
        if (await t.Did(request, "key", "community", r.Id)) return new(null, true);
        var key = NewSecret(t.Chance); var e = new KeyEntry(r.Id, Hash(key), a.Open);
        await t.Journal("key", e, request);
        await SetKey(t, e);
        return new(key, false);
    }
    public Task SetKey(Tx t, KeyEntry e) => t.Do("update communities.community set key_hash = @Hash, key_no = key_no + 1, open_key = coalesce(@Open, open_key) where id = @Community", e);
    static bool IsKey(string? open) { using var k = Paper.PublicKey(open ?? ""); return k != null; }
    public async Task<Yes> Close(Tx t, Caller me, CommunityAsk a)
    {
        var r = await Mine(t, me, a.Community);
        if (!r.Closed) await Shut(t, r.Id);
        return new();
    }
    public async Task Shut(Tx t, Guid id) { await t.Journal("close", new { community = id }); await SetClosed(t, id); }
    public async Task SetClosed(Tx t, Guid id)
    {
        await t.Do("update communities.community set closed = true where id = @id", new { id });
        await t.Do("delete from communities.alive where community = @id", new { id });
    }
    public Task<List<string>> LivingOf(Tx t, Guid account) => t.Many<string>("select id::text from communities.community where owner = @account and not closed", new { account });
    /// <summary>The open key of an open community; null = there is none.</summary>
    public Task<string?> KeyOf(Tx t, Guid id) => t.One<string?>("select open_key from communities.community where id = @id and not closed", new { id });
    public Task<string?> NameOf(Tx t, Guid id) => t.One<string?>("select name from communities.community where id = @id and not closed", new { id });
    /// <summary>The same, and it is held: two acts about one community stand in the journal in the order in which they count.</summary>
    public async Task<bool> Alone(Tx t, Guid id) => await t.One<Guid?>("select id from communities.community where id = @id and not closed for update", new { id }) != null;
    public Task<bool> Open(Tx t, Guid id) => t.One<bool>("select exists (select from communities.community where id = @id and not closed)", new { id });

    /// <summary>A server shows "Server number.secret". One hash, compared in constant time.</summary>
    public async Task<Guid> Server(Tx t, string? head)
    {
        var p = head?.StartsWith("Server ") == true ? head[7..].Split('.') : [];
        if (p.Length == 2 && Guid.TryParse(p[0], out var id) &&
            await t.One<Row>("select id, owner, closed, key_hash as key from communities.community where id = @id", new { id }) is { Closed: false } r &&
            CryptographicOperations.FixedTimeEquals(r.Key, Hash(p[1]))) return id;
        throw new Refuse(Refusals.BadKey, 401);
    }

    /// <summary>COMM-4, 5: into the table without log; the network address is the caller's own, an address at a relay is what it says: whoever answers there under another key is not this city.</summary>
    public async Task<AliveAnswer> Alive(Tx t, Guid id, AliveAsk a, IPAddress from)
    {
        if (a.Port is < 0 or > 65534 || a.Port == 0 && a.Relay == null || a.Relay != null && !Relay(a.Relay) || a.Players < 0 || a.Places is < 1 or > 1000 || a.Version is not { Length: > 0 and <= 40 }
            || a.Set?.Length > 40 || $"{a.Version}{a.Set}".Any(char.IsControl) || a.Network < 0 || a.Labels is < 0 or > Labels.All || a.Until is <= 0 or > 253402300799 || a.State is < CityStates.Open or > CityStates.Trial) throw new Refuse(Refusals.BadRequest);
        var by = a.By is { Length: > 0 and <= 40 } && !a.By.Any(char.IsControl) ? a.By : null;       // a slip in his own words does not take his city out of the list
        await t.Do("""
            insert into communities.alive (community, addresses, players, places, version, set, network, labels, by, until, state, at) values (@id, @addresses, @Players, @Places, @Version, @Set, @Network, @Labels, @by, @Until, @State, @Now)
            on conflict (community) do update set addresses = @addresses, players = @Players, places = @Places, version = @Version, set = @Set, network = @Network, labels = @Labels, by = @by, until = @Until, state = @State, at = @Now
            """, new { id, addresses = new[] { a.Port == 0 ? null : Ip(from, a.Port), a.Relay }.OfType<string>().ToArray(), Players = Math.Min(a.Players, a.Places), a.Places, a.Version, a.Set, a.Network, a.Labels, by, a.Until, a.State, t.Now });
        return new(set.NextAlive, (await t.One<long>("select news from communities.community where id = @id", new { id })).ToString(), t.Now);
    }

    static string Ip(IPAddress a, int port) { if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4(); return "ip:" + new IPEndPoint(new IPAddress(a.GetAddressBytes()), port); }
    bool Relay(string s) => s.Split(':') is [var kind, var n] && set.Relays.Split(',').Contains(kind) && kind != "" && ulong.TryParse(n, out var v) && v > 0 && v.ToString() == n;

    /// <summary>COMM-7: the number is taken by changing the community's own row, which stays held until the commit. So no higher one is ever seen first.</summary>
    public async Task Tell(Tx t, Guid community, string kind, Guid? person, DateTimeOffset? until, long? deletion = null, long? taken = null)
    {
        var n = await t.One<long>("update communities.community set news = news + 1 where id = @community returning news", new { community });
        if (n == 0) return;                                        // the copy that was put back is older than the community
        await t.Do("insert into communities.news (community, n, kind, person, until, entry, at, deletion, taken) values (@community, @n, @kind, @person, @until, @Entry, @Now, @deletion, @taken)", new { community, n, kind, person, until, t.Entry, t.Now, deletion, taken });
    }
    /// <summary>How far the changes of the till are told on.</summary>
    public Task<long> Mark(Tx t) => t.One<long>("select mark from communities.told");
    /// <summary>False = the other copy was faster (OUT-4).</summary>
    public async Task<bool> Moved(Tx t, long n) => await t.Do("update communities.told set mark = @n where mark < @n", new { n }) == 1;
    /// <summary>The city says with its question which news it knows. One that would not understand that something was taken back gets no statement with something bought in it.</summary>
    public Task Knows(Tx t, Guid community, bool looks) => t.Do("update communities.community set knows_looks = @looks where id = @community and knows_looks <> @looks", new { community, looks });
    public Task<bool> KnowsLooks(Tx t, Guid community) => t.One<bool>("select knows_looks from communities.community where id = @community", new { community });
    /// <summary>One order for all communities, or for one that is new.</summary>
    public async Task TellAll(Tx t, Guid bulk, Guid? only = null)
    {
        const string these = "not closed and (@only::uuid is null or id = @only)";
        await t.Do($"select 1 from communities.community where {these} order by id for update", new { only });
        await t.Do($"""
            with told as (update communities.community set news = news + 1 where {these} returning id, news)
            insert into communities.news (community, n, kind, entry, at, bulk) select told.id, told.news, b.kind, @Entry, @Now, b.id from told, communities.bulk b where b.id = @bulk
            """, new { bulk, only, t.Entry, t.Now });
    }
    public async Task Hide(Tx t, Guid community, DateTimeOffset until, DateTimeOffset? say)
    {
        await t.Do("update communities.community set hidden = @until where id = @community", new { community, until }); await Tell(t, community, NewsKinds.Place, null, say);
    }
    /// <summary>COMM-10: never past a piece whose journal line is not written.</summary>
    public async Task<OrdersBody> News(Tx t, Guid community, string? after, string? ask, string world, long life)
    {
        if (!long.TryParse(after ?? "0", out var from) || from < 0 || ask is { Length: > 43 } || ask != null && !ask.All(x => char.IsAsciiLetterOrDigit(x) || x is '-' or '_')) throw new Refuse(Refusals.BadRequest);
        var rows = await t.Many<(long N, string Kind, Guid? Person, DateTimeOffset? Until, DateTimeOffset At, long? Deletion, long? Taken, string? What, string? Text)>("""
            select n, news.kind, person, until, at, deletion, taken, b.what, b.text from communities.news left join communities.bulk b on b.id = news.bulk where community = @community and n > @from
              and n < coalesce((select min(w.n) from communities.news w join shell.journal j on j.id = w.entry where w.community = @community and not j.written), 9223372036854775807)
            order by n limit 500
            """, new { community, from });
        // a page is one signed text and has at most 1.4 MB: what does not fit comes with the next question
        var size = 0; rows = [.. rows.TakeWhile(r => (size += r.Text?.Length ?? 0) <= 700_000)];
        var next = rows.Count == 0 ? from : rows[^1].N;
        // an end within a second counts to the end of that second: no ban ends early. And of what was taken back only the day is told, as in the statements: by the second two cities could find the same person
        return new(world, community.ToString(), Math.Max(next, 1), t.Now.ToUnixTimeSeconds(), life, from, next, t.Now.ToUnixTimeMilliseconds(), [.. rows.Select(r => new Order(r.N, r.Kind, r.Person?.ToString(), r.At.ToUnixTimeSeconds() is var on && r.Kind == NewsKinds.LooksChanged ? on - on % 86_400 : on, r.Until is { } u ? (u.UtcTicks + TimeSpan.TicksPerSecond - 1) / TimeSpan.TicksPerSecond - DateTimeOffset.UnixEpoch.Ticks / TimeSpan.TicksPerSecond : null, r.Deletion, r.What, r.Text, r.Taken))], ask);
    }
    /// <summary>DEL-9: the last word this community was told about a deletion; like the news only when its journal line is written.</summary>
    /// <summary>Have communities heard of this deletion about anybody but these?</summary>
    public Task<bool> OfAnother(Tx t, long deletion, Guid[] persons) => t.One<bool>("select exists (select from communities.news where deletion = @deletion and not person = any(@persons))", new { deletion, persons });
    public async Task<DeletionBody> LastWord(Tx t, Guid community, long deletion, string world)
    {
        var r = await t.One<(long N, string Kind, Guid Person, DateTimeOffset At)?>("""
            select w.n, w.kind, w.person, w.at from communities.news w join shell.journal j on j.id = w.entry
            where w.community = @community and w.deletion = @deletion and j.written order by w.n desc limit 1
            """, new { community, deletion });
        if (r is not { } x) throw new Refuse(Refusals.NoSuchDeletion, 404);
        if (x.Kind == NewsKinds.Locked) throw new Refuse(Refusals.BeingSettled, 409);
        return new(world, community.ToString(), x.N, t.Now.ToUnixTimeSeconds(), deletion, x.Person.ToString(), x.Kind, x.At.ToUnixTimeSeconds());
    }
    public Task NewLife(Tx t, long life) => t.Do("update communities.community set news = @first", new { first = life << 32 });

    // ---- the list: made ready every few seconds, asked for from memory (COMM-6)
    volatile ServersAnswer? list;
    public ServersAnswer List => list ?? throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 2 };
    public static CityRow[] Fitting(IEnumerable<CityRow> rows) { var size = 0; return [.. rows.TakeWhile(c => (size += JsonSerializer.SerializeToUtf8Bytes(c, Json.Default.CityRow).Length + 1) < 1_000_000)]; }
    public async Task MakeList(Tx t)
    {
        var rows = await t.Many<(string Id, string Name, string Key, string Addresses, int Players, int Places, string Version, string? Set, int Network, int Labels, string? By, long? Until, int State)>("""
            select c.id::text, c.name, c.open_key, array_to_string(a.addresses, ' '), a.players, a.places, a.version, a.set, a.network, a.labels, a.by, a.until, a.state from communities.alive a join communities.community c on c.id = a.community
            left join door.account o on o."Id" = c.owner where a.at > @from and not c.closed and coalesce(c.hidden <= @Now, true) and coalesce(o."ShutUntil" <= @Now, true)
              and not exists (select from door.buyer b join door.shut_by s on s.hash = b.hash where b.account = c.owner and s.until > @Now) order by a.players desc, c.id limit 1000
            """, new { from = t.Now - Silent, t.Now });
        // a signed text has at most 1.4 MB, with a third on top for its form: the emptiest cities go first
        var cities = Fitting(rows.Select(r => new CityRow(r.Id, r.Name, r.Key, r.Addresses.Split(' '), r.Players, r.Places, r.Version, r.Set, r.Network, r.Labels, r.By, r.Until, r.State)));
        var (keys, text) = ("", ""); try { (keys, text) = signers.Both(Kinds.Cities, JsonSerializer.SerializeToUtf8Bytes(new CitiesBody(set.World, t.Now.ToUnixTimeMilliseconds(), t.Now.ToUnixTimeSeconds(), cities), Json.Default.CitiesBody)); } catch (Refuse) { list = null; throw; }      // without a key that counts there is no list, also not the last one
        list = new(keys, text);
    }
}
