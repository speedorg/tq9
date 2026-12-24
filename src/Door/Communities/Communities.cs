using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Online.Contract;
using Online.Door;
using Online.Shell;

namespace Online.Communities;

public sealed class Places(TimeProvider clock, DoorSettings set)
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
        if (await t.One<Guid?>("select id from communities.community where owner = @Account and request = @request", new { me.Account, request }) is { } had) return new(had.ToString(), null, true);
        if (await t.One<int>("select count(*)::int from communities.community where owner = @Account and not closed", me) >= Most) throw new Refuse(Refusals.TooMany, 409);
        var (id, key) = (t.Chance.Id(), NewSecret(t.Chance));
        await t.Do("""
            insert into communities.community (id, owner, request, name, key_hash, key_no, news, made)
            values (@id, @Account, @request, @name, @hash, 1, (select life << 32 from shell.gate), @Now)
            """, new { id, me.Account, request, name, hash = Hash(key), t.Now });
        return new(id.ToString(), key, false);
    }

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
        var r = await Mine(t, me, a.Community);
        if (r.Closed) throw new Refuse(Refusals.NotYours, 403);
        if (await t.Did(request, "key", "community", r.Id)) return new(null, true);
        var key = NewSecret(t.Chance); var hash = Hash(key);
        await t.Journal("key", new { community = r.Id, hash }, request);
        await SetKey(t, r.Id, hash);
        return new(key, false);
    }
    public Task SetKey(Tx t, Guid id, byte[] hash) => t.Do("update communities.community set key_hash = @hash, key_no = key_no + 1 where id = @id", new { id, hash });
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

    /// <summary>COMM-4, 5: into the table without log; the address is the caller's own.</summary>
    public async Task<AliveAnswer> Alive(Tx t, Guid id, AliveAsk a, string address)
    {
        if (a.Port is < 1 or > 65535 || a.Players < 0 || a.Places is < 1 or > 1000 || a.Version is not { Length: > 0 and <= 40 }) throw new Refuse(Refusals.BadRequest);
        await t.Do("""
            insert into communities.alive (community, address, port, players, places, version, at) values (@id, @address, @Port, @Players, @Places, @Version, @Now)
            on conflict (community) do update set address = @address, port = @Port, players = @Players, places = @Places, version = @Version, at = @Now
            """, new { id, address, a.Port, Players = Math.Min(a.Players, a.Places), a.Places, a.Version, t.Now });
        return new(set.NextAlive, (await t.One<long>("select news from communities.community where id = @id", new { id })).ToString(), t.Now);
    }

    /// <summary>COMM-7: the number is taken by changing the community's own row, which stays held until the commit. So no higher one is ever seen first.</summary>
    public async Task Tell(Tx t, Guid community, string kind, Guid person, DateTimeOffset? until)
    {
        var n = await t.One<long>("update communities.community set news = news + 1 where id = @community returning news", new { community });
        if (n == 0) return;                                        // the copy that was put back is older than the community
        await t.Do("insert into communities.news (community, n, kind, person, until, entry) values (@community, @n, @kind, @person, @until, @Entry)", new { community, n, kind, person, until, t.Entry });
    }
    /// <summary>COMM-10: never past a piece whose journal line is not written.</summary>
    public async Task<(NewsItem[] Items, string Next)> News(Tx t, Guid community, string? after)
    {
        if (!long.TryParse(after ?? "0", out var from) || from < 0) throw new Refuse(Refusals.BadRequest);
        var rows = await t.Many<(long N, string Kind, Guid Person, DateTimeOffset? Until)>("""
            select n, kind, person, until from communities.news where community = @community and n > @from
              and n < coalesce((select min(w.n) from communities.news w join shell.journal j on j.id = w.entry where w.community = @community and not j.written), 9223372036854775807)
            order by n limit 500
            """, new { community, from });
        return (rows.Select(r => new NewsItem(r.N.ToString(), r.Kind, r.Person.ToString(), r.Until)).ToArray(), (rows.Count == 0 ? from : rows[^1].N).ToString());
    }
    public Task NewLife(Tx t, long life) => t.Do("update communities.community set news = @first", new { first = life << 32 });

    // ---- the list: made ready every few seconds, asked for from memory (COMM-6)
    volatile byte[] list = JsonSerializer.SerializeToUtf8Bytes(new ServersAnswer(DateTimeOffset.MinValue, []), Json.Default.ServersAnswer);
    public byte[] List => list;
    public async Task MakeList(Tx t)
    {
        var rows = await t.Many<ServerRow>("""
            select c.id::text as community, c.name, a.address, a.port, a.players, a.places, a.version from communities.alive a join communities.community c on c.id = a.community
            join door.account o on o."Id" = c.owner where a.at > @from and not c.closed and coalesce(o."ShutUntil" <= @Now, true) order by a.players desc, c.id
            """, new { from = clock.GetUtcNow() - Silent, t.Now });
        list = JsonSerializer.SerializeToUtf8Bytes(new ServersAnswer(t.Now, rows.ToArray()), Json.Default.ServersAnswer);
    }
}
