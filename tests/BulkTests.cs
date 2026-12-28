using System.Text;
using System.Text.Json;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>BULK: orders to all cities, with a second key; and a city out of our list.</summary>
public sealed class Calls
{
    static readonly string File = new('a', 64), Other = new('b', 64);
    static BulkBody Body(Stack s, string kind, string what, int seconds = 0) { var now = s.Now.ToUnixTimeSeconds(); return new(s.World, now, now, kind, what, now + seconds); }
    static Task<Said<Yes>> Send(Client c, string text, Guid? request = null) => c.Post<Yes>("/staff/bulk", new BulkAsk((request ?? Guid.NewGuid()).ToString(), text, "tester"));
    /// <summary>With a second key whose list all copies have.</summary>
    static async Task<Own> Make() { var o = await Own.Make(); o.Stack.NewKey(Kinds.Bulk, "b1"); await Known(o); return o; }
    static Task Known(Own o) => Later.Until(async () => { foreach (var x in Stack.Copies) if ((await o.C.Get<KeysAnswer>("/v1/keys", null, x)).Ok.Keys != o.Stack.KeysNow) return false; return true; }, 20);

    [Fact] public async Task ToEverybody()
    {
        await using var o = await Make(); var (s, c) = (o.Stack, o.C); var one = await c.NewCity(await c.Enter("one")); var closed = await c.NewCity(await c.Enter("two")); await one.Listen(); var owner = await c.Enter("three"); var gone = await c.NewCity(owner); Say.Yes(await c.As<Yes>(owner, "/v1/communities/close", new CommunityAsk(gone.Id)));
        var text = s.SignBulk("b1", Body(s, NewsKinds.FileBack, File, 3600)); var request = Guid.NewGuid(); Say.Yes(await Send(c, text, request)); Say.Yes(await Send(c, text, request)); Say.Is(Refusals.BadRequest, await Send(c, s.SignBulk("b1", Body(s, NewsKinds.FileBack, Other)), request)); Say.Yes(await Send(c, s.SignBulk("b1", Body(s, NewsKinds.Build, "0.9.1"))));
        Assert.Equal(2 * 2, await s.Ask<long>("select count(*) from communities.news")); var late = await c.NewCity(await c.Enter("late"));
        foreach (var city in new[] { one, closed, late })
        {
            await city.Listen(); Assert.False(city.Gate.IsBack(NewsKinds.FileBack, File)); Assert.True(city.Gate.IsBack(NewsKinds.Build, "0.9.1")); Assert.False(city.Gate.IsBack(NewsKinds.Build, "0.9.2")); Assert.Equal(2, city.Gate.Backs().Count);
        }
        await c.MoveClock(TimeSpan.FromMinutes(61)); await one.Listen(); Assert.True(one.Gate.IsBack(NewsKinds.FileBack, File)); Assert.False(one.Gate.IsBack(NewsKinds.FileBack, Other)); one.Restart(); Assert.True(one.Gate.IsBack(NewsKinds.FileBack, File));
        // the second key was stolen: nothing it signed counts, and another one may sign the same
        s.NewKey(Kinds.Bulk, "b2"); s.WithdrawKey("b1"); await Known(o); await one.Listen(); Assert.False(one.Gate.IsBack(NewsKinds.FileBack, File)); Assert.Empty(one.Gate.Backs()); Say.Is(Refusals.WrongKey, await Send(c, text));
        Say.Yes(await Send(c, s.SignBulk("b2", Body(s, NewsKinds.FileBack, File)))); await one.Listen(); Assert.True(one.Gate.IsBack(NewsKinds.FileBack, File));
    }
    /// <summary>Our own machine is taken over: with the key for news alone nobody calls anything back.</summary>
    [Fact] public async Task OnlyWithTheSecondKey()
    {
        await using var o = await Make(); var (s, c) = (o.Stack, o.C); var city = await c.NewCity(await c.Enter("one")); var o1 = await city.Listen(); var good = s.SignBulk("b1", Body(s, NewsKinds.FileBack, File));
        string byNews = s.SignWith("orders-o1.pem", Kinds.Bulk, "o1", JsonSerializer.SerializeToUtf8Bytes(Body(s, NewsKinds.FileBack, File), Json.Default.BulkBody));
        var n = o1.Next; Order Next(string kind, string? what, string? text) => new(++n, kind, null, 1, null, null, what, text);
        Order[] bad = [Next(NewsKinds.FileBack, File, null), Next(NewsKinds.FileBack, File, byNews), Next(NewsKinds.FileBack, File, "x"), Next(NewsKinds.FileBack, File, new string('x', 3000)), Next(NewsKinds.FileBack, null, null), Next("a-new-kind", null, null)];
        var body = o1 with { After = o1.Next, Next = n + 1, Orders = [.. bad, new(n + 1, NewsKinds.Banned, "somebody", 1)], Ask = null, Now = s.Now.ToUnixTimeMilliseconds() };
        string Signs(OrdersBody b) => s.SignWith("orders-o1.pem", Kinds.Orders, "o1", JsonSerializer.SerializeToUtf8Bytes(b, Json.Default.OrdersBody)); Assert.Null(city.Gate.Take(new(s.KeysNow, Signs(body))));
        Assert.Empty(city.Gate.Backs()); Assert.False(city.Gate.IsBack(NewsKinds.FileBack, File)); Assert.False(city.Gate.IsBack(NewsKinds.FileBack, Other)); Assert.True(city.Gate.Memory().Banned.ContainsKey("somebody"));
        // what can never count is not kept
        Assert.DoesNotContain("x", city.Gate.Memory().Back ?? []);
        // only the inner text says what is called back
        n += 2; Assert.Null(city.Gate.Take(new(s.KeysNow, Signs(body with { After = n - 1, Next = n, Orders = [new(n, NewsKinds.Build, null, 1, null, null, Other, good)] })))); Assert.True(city.Gate.IsBack(NewsKinds.FileBack, File)); Assert.False(city.Gate.IsBack(NewsKinds.Build, Other)); n--;
        // an order about a person needs one
        Assert.Equal(Refusals.BrokenText, city.Gate.Take(new(s.KeysNow, Signs(body with { After = n + 1, Next = n + 2, Orders = [new(n + 2, NewsKinds.Banned, null, 1)] }))));
        // the same is seen before it is sent
        Say.Is(Refusals.WrongKey, await Send(c, byNews)); foreach (var b in new[] { Body(s, NewsKinds.FileBack, "abc"), Body(s, NewsKinds.FileBack, new('A', 64)), Body(s, NewsKinds.Build, ""), Body(s, NewsKinds.Banned, File), Body(s, NewsKinds.Build, "1", -5) }) Say.Is(Refusals.BrokenText, await Send(c, s.SignBulk("b1", b)));
        Say.Is(Refusals.BadRequest, await Send(c, s.SignBulk("b1", Body(s, NewsKinds.Build, "1", 31 * 86400)))); Say.Is(Refusals.BrokenText, await Send(c, "x")); Assert.Equal(0, await s.Ask<long>("select count(*) from communities.bulk"));
        // and the program does not start beside such a key
        s.KillAll(); System.IO.File.Copy(System.IO.Path.Combine(s.Folder, "roots", "bulk-b1.pem"), System.IO.Path.Combine(s.Keys, "bulk-b1.pem")); Assert.DoesNotContain("READY", await s.Start("a"));
    }
    /// <summary>One copy of ours knows the new key already, the city does not: it keeps the order, and counts it when it knows the key.</summary>
    [Fact] public async Task KeyComesLater()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, o.C); var city = await c.NewCity(await c.Enter("one")); var o1 = await city.Listen(); var before = s.KeysNow; s.NewKey(Kinds.Bulk, "b1"); var now = s.Now.ToUnixTimeSeconds();
        var soon = s.SignBulk("b1", Body(s, NewsKinds.Build, "7", 200)); var good = s.SignBulk("b1", Body(s, NewsKinds.FileBack, File) with { At = now - 600, From = now - 600 }); var n = o1.Next;
        Assert.Null(city.Gate.Take(new(before, s.SignWith("orders-o1.pem", Kinds.Orders, "o1", JsonSerializer.SerializeToUtf8Bytes(o1 with { After = n, Next = n + 2, Orders = [new(n + 1, NewsKinds.FileBack, null, 1, null, null, File, good), new(n + 2, NewsKinds.Build, null, 1, null, null, "7", soon)], Ask = null }, Json.Default.OrdersBody)))));
        Assert.False(city.Gate.IsBack(NewsKinds.FileBack, File)); city.Restart(); Assert.Null(city.Gate.TakeKeys(s.KeysNow)); Assert.True(city.Gate.IsBack(NewsKinds.FileBack, File));
        // its clock is four minutes fast, which it may be; what counts in three minutes does not count yet
        var fast = new Fast(TimeSpan.FromMinutes(4)); var gate = new CityGate(city.Gate.Memory(), fast, city.Open, s.Roots); Assert.False(gate.IsBack(NewsKinds.Build, "7")); Assert.Null(gate.Take((await c.Get<NewsAnswer>("/v1/news?" + gate.Question(), city.Auth)).Ok)); Assert.True(gate.IsBack(NewsKinds.FileBack, File)); Assert.False(gate.IsBack(NewsKinds.Build, "7"));
        // an older list, which somebody brings, says that the key was withdrawn: from then on it counts no more
        var changes = gate.KeyChanges; Assert.Equal(Refusals.NotNewer, gate.TakeKeys(s.KeyList(1, s.Book.Rows.Select(k => k.Kid == "b1" ? k with { Withdrawn = true } : k)))); Assert.False(gate.IsBack(NewsKinds.FileBack, File)); Assert.Empty(gate.Backs()); Assert.True(gate.KeyChanges > changes);
    }
    sealed class Fast(TimeSpan by) : TimeProvider { public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + by; }
    /// <summary>Hundreds of the longest texts there can be: page after page, none of them too long, none lost.</summary>
    [Fact] public async Task ManyFit()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, o.C); var city = await c.NewCity(await c.Enter("one")); var o1 = await city.Listen(); var entry = await s.Ask<Guid>("select id from shell.journal limit 1");
        // signed with a key that the city does not know: it has to keep all of them
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256); var now = s.Now.ToUnixTimeSeconds();
        string One(int i, int more) => Signed.Write(Kinds.Bulk, "zz", key, System.Text.Encoding.UTF8.GetBytes($$"""{"iss":"{{s.World}}","num":{{now}},"iat":{{now}},"kind":"build-dangerous","what":"v{{i + 1000}}","from":{{now}},"more":"{{new string('x', more)}}"}"""));
        var fits = 1250; while (One(0, fits + 1).Length <= 2048) fits++; var texts = Enumerable.Range(1, 900).Select(i => One(i, fits)).ToArray(); Assert.InRange(texts[^1].Length, 2040, 2048);
        await s.Sql($"insert into communities.bulk (id, kind, what, text, made) select gen_random_uuid(), 'build-dangerous', rpad('v', 40, 'v'), x, now() from unnest(string_to_array('{string.Join(',', texts)}', ',')) x; insert into communities.news (community, n, kind, entry, at, bulk) select '{city.Id}', {o1.Next} + row_number() over (order by b.id), b.kind, '{entry}', now(), b.id from communities.bulk b; update communities.community set news = {o1.Next + 900}");
        for (var i = 0; i < 9 && city.Gate.After != $"{o1.Next + 900}"; i++) { var a = (await city.News()).Ok; Assert.InRange(a.Orders.Length, 1, Signed.MaxLength); Assert.Null(city.Gate.Take(a)); } Assert.Equal($"{o1.Next + 900}", city.Gate.After); Assert.Equal(900, city.Gate.Memory().Back!.Length); Assert.Empty(city.Gate.Backs());
    }
    [Fact] public async Task WhoeverRegistersNow()
    {
        await using var o = await Make(); var (s, c) = (o.Stack, o.C); var people = new List<Person>(); for (var i = 0; i < 24; i++) people.Add(await c.Enter("p" + i));
        // an order is on its way: it has seen who is there, and is not done for two seconds. All of them register meanwhile
        var first = await c.NewCity(await c.Enter("first")); await s.Sql($"create function public.slow() returns trigger language plpgsql as 'begin perform pg_sleep(2); return null; end'; create trigger slow after insert on communities.news for each row when (new.community = '{first.Id}') execute function public.slow()");
        var send = Send(c, s.SignBulk("b1", Body(s, NewsKinds.FileBack, File))); await Task.Delay(300); var cities = await Task.WhenAll(people.Select(async (p, i) => { await Task.Delay(i * 40); return await c.NewCity(p); })); Say.Yes(await send);
        foreach (var city in cities) { var heard = await city.Listen(); Assert.True(city.Gate.IsBack(NewsKinds.FileBack, File)); Assert.Equal(1, await s.Ask<long>($"select count(*) from communities.news where community = '{city.Id}'")); }
    }
    [Fact] public async Task OutOfTheList()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, o.C); var p = await c.Enter("ana"); var city = await c.NewCity(p); Say.Yes(await city.Alive()); async Task<bool> Shown() => (await c.Cities("a")).Any(r => r.Community == city.Id); await Later.Until(Shown); await city.Listen(); Assert.True(city.Gate.Listed);
        Task<Said<Yes>> Place(DateTimeOffset? until = null, bool back = false, Guid? request = null, string? id = null) => c.Post<Yes>("/staff/place", new PlaceAsk((request ?? Guid.NewGuid()).ToString(), id ?? city.Id, "tester", until, back));
        var request = Guid.NewGuid(); Say.Yes(await Place(request: request)); await Later.Until(async () => !await Shown(), 20); await city.Listen(); Assert.False(city.Gate.Listed); Assert.Null(city.Join(p, (await c.Pass(p, city.Id)).Ok.Pass));
        // the first letter comes once more after it is back
        Say.Yes(await Place(back: true)); Say.Yes(await Place(request: request)); await Later.Until(Shown, 20); await Later.Until(async () => { await city.Listen(); return city.Gate.Listed; }, 5);
        Say.Yes(await Place(s.Now.AddMinutes(10))); await Later.Until(async () => !await Shown(), 20); await city.Listen(); Assert.False(city.Gate.Listed); await c.MoveClock(TimeSpan.FromMinutes(11)); Say.Yes(await city.Alive()); await Later.Until(Shown, 20); Assert.True((await city.Listen()) != null && city.Gate.Listed);
        Say.Is(Refusals.BadRequest, await Place(s.Now.AddMinutes(-1))); Say.Is(Refusals.BadRequest, await Place(s.Now.AddMinutes(1), true)); Say.Is(Refusals.NoSuchCommunity, await Place(id: Guid.NewGuid().ToString()));
    }
}

public sealed class CallsAlone
{
    /// <summary>LOOKS-1: a door that knows of no till cannot say what he has.</summary>
    [Fact] public async Task NoTill()
    {
        await using var o = await Own.Make(); var c = o.C; var kim = await c.Enter("kim"); var city = await c.NewCity(kim); Say.Yes(await c.Pass(kim, city.Id)); Say.Is(Refusals.TryAgain, await c.As<LooksAnswer>(kim, "/v1/looks", new LooksAsk(city.Id)));
    }
    /// <summary>The copy is older than the order, than a city and than the word about its place.</summary>
    [Fact] public async Task WeWerePutBack()
    {
        await using var o = await Own.Make(); var (s, c) = (o.Stack, new Client(o.Stack) { Patience = 20 }); s.NewKey(Kinds.Bulk, "b1"); var one = await c.NewCity(await c.Enter("one")); await one.Listen(); await Task.Delay(6500); var file = new string('c', 64);
        s.KillAll(); await s.Backup(); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x); var now = s.Now.ToUnixTimeSeconds();
        Say.Yes(await c.Post<Yes>("/staff/bulk", new BulkAsk(Guid.NewGuid().ToString(), s.SignBulk("b1", new(s.World, 1, now, NewsKinds.FileBack, file, now)), "t"))); await one.Listen(); var two = await c.NewCity(await c.Enter("two")); Say.Yes(await c.Post<Yes>("/staff/place", new PlaceAsk(Guid.NewGuid().ToString(), one.Id, "t")));
        s.KillAll(); await s.Restore(); var (code, said) = await s.Open(); Assert.True(code == 0, said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        var three = await c.NewCity(await c.Enter("three")); Say.Yes(await one.Alive()); foreach (var city in new[] { one, two, three }) { await city.Listen(); Assert.True(city.Gate.IsBack(NewsKinds.FileBack, file)); }
        Assert.False(one.Gate.Listed); Assert.Single(one.Gate.Backs()); await Later.Until(async () => (await c.Cities()).Length == 0, 20);
    }
}
