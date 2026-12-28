using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CsCheck;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

public sealed class Communities(Shared s) : Backend(s)
{
    [Fact] public async Task AtMostThree()
    {
        var p = await Somebody(); var all = await AtOnce(200, i => C.Register(p, "City " + i));
        Assert.Equal(3, all.Count(a => a.No == null)); Assert.All(all.Where(a => a.No != null), a => Say.Is(Refusals.TooMany, a));
        Assert.Equal(3, await Stack.Ask<long>($"select count(*) from communities.community where owner = '{p.Account}'"));
        Say.Yes(await C.As<Yes>(p, "/v1/communities/close", new CommunityAsk(all.First(a => a.No == null).Ok.Community))); Say.Yes(await C.Register(p, "Another"));
    }
    [Fact] public async Task AtMostThreeAlsoWhenAllHaveCounted()
    {
        // new rows are held up, so that whoever does not wait for the others has counted "none yet"
        var p = await Somebody(); await using var held = new Npgsql.NpgsqlConnection(await Stack.AdminLine()); await held.OpenAsync(); await using var t = await held.BeginTransactionAsync();
        await using (var q = new Npgsql.NpgsqlCommand("lock table communities.community in share mode", held, t)) await q.ExecuteNonQueryAsync();
        var all = AtOnce(10, i => C.Register(p, "City " + i)); await Task.Delay(1500); await t.CommitAsync();
        Assert.Equal(3, (await all).Count(a => a.No == null));
    }
    [Fact] public async Task SameRequest()
    {
        var p = await Somebody(); var r = Guid.NewGuid(); var all = await AtOnce(30, _ => C.Register(p, "Twice", r));
        Assert.Single(all.Select(a => a.Ok.Community).Distinct()); Assert.Equal(1, all.Count(a => a.Ok.Key != null)); Assert.Equal(29, all.Count(a => a.Ok.Again));
    }
    [Fact] public async Task Names()
    {
        var p = await Somebody(); foreach (var bad in new[] { "", "  a ", "a\nbc", new string('x', 41) }) Say.Is(Refusals.BadName, await C.Register(p, bad)); Say.Yes(await C.Register(p, "Zoë's 天国 ' ; drop"));
    }
    [Fact] public async Task NewKeyKillsTheOld()
    {
        var p = await Somebody(); var city = await C.NewCity(p); Say.Yes(await city.Alive()); var old = city.Key;
        city.Key = (await C.NewKey(p, city.Id)).Ok.Key!; Say.Yes(await city.Alive());
        city.Key = old; Say.Is(Refusals.BadKey, await city.Alive()); Say.Is(Refusals.BadKey, await city.News());
    }
    [Fact] public async Task NewKeyAskedTwice()
    {
        // the first answer is slow and arrives last: its key must be the one that counts
        var p = await Somebody(); var city = await C.NewCity(p); var r = Guid.NewGuid(); var all = await AtOnce(10, _ => C.NewKey(p, city.Id, r)); city.Key = Assert.Single(all, a => a.Ok.Key != null).Ok.Key!; Say.Yes(await city.Alive()); Assert.Equal(9, all.Count(a => a.Ok.Again));
    }
    [Fact] public async Task MorePlayersThanPlaces()
    {
        var city = await C.NewCity(await Somebody()); Say.Yes(await city.Alive(7777, 2_000_000_000)); Assert.Equal(64, await Stack.Ask<int>($"select players from communities.alive where community = '{city.Id}'"));
    }
    [Fact] public async Task AddressIsTheirs()
    {
        var city = await C.NewCity(await Somebody());
        using var q = new HttpRequestMessage(HttpMethod.Post, Stack.Address("a") + "/v1/alive") { Content = new StringContent("{\"port\":7777,\"players\":1,\"places\":9,\"version\":\"1\",\"address\":\"6.6.6.6\"}", Encoding.UTF8, "application/json") };
        q.Headers.TryAddWithoutValidation("Authorization", city.Auth); q.Headers.TryAddWithoutValidation("X-Forwarded-For", "6.6.6.6"); using var h = new HttpClient(); (await h.SendAsync(q)).EnsureSuccessStatusCode();
        Assert.Equal("ip:127.0.0.1:7777", await Stack.Ask<string>($"select addresses[1] from communities.alive where community = '{city.Id}'"));
    }
}

public sealed class News(Shared s) : Backend(s)
{
    [Fact] public async Task NothingSkipped()
    {
        var city = await C.NewCity(await Somebody()); var other = await C.NewCity(await Somebody());
        var people = await AtOnce(40, async i => { var p = await C.Enter(Name("n" + i)); return (p, Here: (await C.Pass(p, city.Id)).Ok.Person, There: (await C.Pass(p, other.Id)).Ok.Person); });
        var stop = false; var heard = new List<Order>();
        var reader = Task.Run(async () => { for (var after = "0"; ;) { var last = Volatile.Read(ref stop); var n = await city.Read(after); heard.AddRange(n.Orders); after = n.Next.ToString(); if (last) return; } });
        await AtOnce(40, async i => { Say.Yes(await C.Ban(people[i].p.Account)); return 0; }); Volatile.Write(ref stop, true); await reader;
        Assert.Equal(people.Select(p => p.Here).Order(), heard.Select(h => h.Who).Order()); Assert.Equal(Enumerable.Range(1, 40).Select(n => (long)n), heard.Select(h => h.N));
        Assert.Equal(people.Select(p => p.There).Order(), (await other.Read("0")).Orders.Select(h => h.Who).Order());
        Assert.Equal(heard, (await city.Read("0")).Orders); Assert.Empty((await city.Read("40")).Orders);
    }
}

public sealed class Pass(Shared s) : Backend(s)
{
    async Task<(Person P, City City, string Paper)> Ready()
    {
        var p = await Somebody(); var city = await C.NewCity(await Somebody()); await city.Listen(); return (p, city, (await C.Pass(p, city.Id)).Ok.Pass);
    }
    [Fact] public async Task TwoCommunities()
    {
        var p = await Somebody(); var owner = await Somebody(); var one = await C.NewCity(owner); var two = await C.NewCity(owner); await one.Listen(); await two.Listen();
        var a = (await C.Pass(p, one.Id)).Ok; var b = (await C.Pass(p, two.Id)).Ok; Assert.NotEqual(a.Person, b.Person); Assert.Equal(a.Person, (await C.Pass(p, one.Id)).Ok.Person);
        Assert.Null(one.Join(p, a.Pass)); Assert.Equal(Refusals.PassOtherServer, two.Join(p, a.Pass));
        // nothing in the paper leads to him
        var text = Encoding.UTF8.GetString(Paper.Bytes(a.Pass.Split('.')[1])!); Assert.DoesNotContain(p.Account, text); Assert.DoesNotContain(p.Login, text);
        Assert.DoesNotContain(p.Account.Replace("-", ""), text);
    }
    [Fact] public async Task TwoHundredAtOnce()
    {
        var p = await Somebody(); var city = await C.NewCity(await Somebody()); p.PublicKey(city.Id);
        Assert.Single((await AtOnce(200, async _ => (await C.Pass(p, city.Id)).Ok.Person)).Distinct());
    }
    [Fact] public async Task KeyPerCommunity()
    {
        var p = await Somebody(); var q = await Somebody(); var one = await C.NewCity(q); var two = await C.NewCity(q); var key = p.PublicKey(one.Id);
        Say.Yes(await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(one.Id, key))); Say.Is(Refusals.KeyUsedElsewhere, await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(two.Id, key))); Say.Is(Refusals.KeyUsedElsewhere, await C.As<PassAnswer>(q, "/v1/pass", new PassAsk(one.Id, key)));
        foreach (var bad in new[] { "", "AAAA", key[..^4] }) Say.Is(Refusals.BadKey, await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(two.Id, bad)));
        Say.Is(Refusals.NoSuchCommunity, await C.Pass(p, Guid.NewGuid().ToString()));
        using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP384)) Say.Is(Refusals.BadKey, await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(two.Id, Paper.Text(other.ExportSubjectPublicKeyInfo()))));
        using (var other = ECDsa.Create(ECCurve.CreateFromFriendlyName("secP256k1"))) Say.Is(Refusals.BadKey, await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(two.Id, Paper.Text(other.ExportSubjectPublicKeyInfo()))));
    }
    [Fact] public async Task NewKeyKeepsTheNumber()
    {
        var (p, city, _) = await Ready(); var was = (await C.Pass(p, city.Id)).Ok.Person; var old = p.PublicKey(city.Id); p.Keys.Clear(); Assert.Equal(was, (await C.Pass(p, city.Id)).Ok.Person);
        // the old key is still in passes that are good for three days: nowhere else, and for nobody else
        var other = await C.NewCity(await Somebody()); Say.Is(Refusals.KeyUsedElsewhere, await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(other.Id, old))); Say.Is(Refusals.KeyUsedElsewhere, await C.As<PassAnswer>(await Somebody(), "/v1/pass", new PassAsk(city.Id, old)));
        Assert.Equal(was, (await C.As<PassAnswer>(p, "/v1/pass", new PassAsk(city.Id, old))).Ok.Person);
    }
    [Fact] public async Task CopiedPass()
    {
        var (p, city, paper) = await Ready(); var thief = new Person("thief"); Assert.Equal(Refusals.PassNotHolder, city.Join(thief, paper));
        for (var i = 0; i < 3; i++) Assert.Null(city.Join(p, paper));            // his own works as often as he likes
        var q = city.Gate.Challenge(); var proof = p.Prove(city.Id, q, city.Open); Assert.Null(city.Gate.Check(paper, q, proof, out _)); Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, q, proof, out _));   // a proof counts once
        var other = city.Gate.Challenge(); Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, other, proof, out _)); Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, "mine", p.Prove(city.Id, "mine", city.Open), out _));
    }
    NewsAnswer Signs(NewsAnswer a, Func<OrdersBody, OrdersBody> change) => a with { Orders = Stack.SignWith("orders-o1.pem", Kinds.Orders, "o1", JsonSerializer.SerializeToUtf8Bytes(change(Stack.Read(a)), Json.Default.OrdersBody)) };
    /// <summary>PASS-4: a false city lets him come to it and shows his proof to the real one.</summary>
    [Fact] public async Task FalseCityPassesOn()
    {
        var (p, city, paper) = await Ready(); var its = City.NewKey(); var q = city.Gate.Challenge(); Assert.NotEqual(its.Open, city.Open);
        Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, q, p.Prove(city.Id, q, its.Open), out _));                    // he signed the key he saw
        // and he need not get that far: pass and list say which key the real one has
        Assert.Equal(city.Open, (await C.Pass(p, city.Id)).Ok.City); Say.Yes(await city.Alive(relay: "relay:76500000000000001")); CityRow? row = null; await Later.Until(async () => (row = (await C.Cities()).FirstOrDefault(r => r.Community == city.Id)) != null); Assert.Equal(city.Open, row!.Key);
        Assert.Equal("ip:127.0.0.1:7777 relay:76500000000000001", string.Join(' ', row.Addresses));
    }
    /// <summary>What the real city says of itself, and what it may not.</summary>
    [Fact] public async Task AddressesHaveAKind()
    {
        var (_, city, _) = await Ready(); foreach (var bad in new[] { "ip:1", "relay:0", "relay:01", "relay:", "relay", "other:5", ":5", "relay:18446744073709551616", "relay:1:2" }) Say.Is(Refusals.BadRequest, await city.Alive(relay: bad));
        Say.Is(Refusals.BadRequest, await city.Alive(0)); Say.Is(Refusals.BadRequest, await city.Alive(65535)); Say.Yes(await city.Alive(0, relay: "relay:18446744073709551615")); await Later.Until(async () => (await C.Cities()).Any(r => r.Community == city.Id && r.Addresses is ["relay:18446744073709551615"]));
    }
    /// <summary>A new machine: secret and open key change together; without an open key only the secret does.</summary>
    [Fact] public async Task NewOpenKey()
    {
        var owner = await Somebody(); var city = await C.NewCity(owner); _ = (await C.NewKey(owner, city.Id)).Ok; Assert.Equal(city.Open, (await C.Pass(owner, city.Id)).Ok.City); var next = City.NewKey();
        Say.Is(Refusals.BadKey, await C.NewKey(owner, city.Id, open: "AAAA")); Say.Is(Refusals.BadKey, await C.Register(owner, "No key", open: "")); _ = (await C.NewKey(owner, city.Id, open: next.Open)).Ok; Assert.Equal(next.Open, (await C.Pass(owner, city.Id)).Ok.City);
    }
    /// <summary>News with a hole before them are not taken, and nothing of them counts.</summary>
    [Fact] public async Task NothingMissing()
    {
        var (p, city, paper) = await Ready(); Say.Yes(await C.Ban(p.Account)); var all = await city.Read("0"); var later = (await city.News(all.Next.ToString())).Ok; Assert.Equal(Refusals.OrdersMissing, city.Gate.Take(later)); Assert.Null(city.Join(p, paper));
        foreach (var bad in new Func<OrdersBody, OrdersBody>[] { o => o with { Next = o.Next + 5 }, o => o with { Orders = [] }, o => o with { Orders = [o.Orders[0], o.Orders[0]] }, o => o with { Orders = [o.Orders[0] with { N = 0 }] } }) Assert.Equal(Refusals.BrokenText, city.Gate.Take(Signs((await city.News("0")).Ok, bad)));
        Say.Is(Refusals.BadRequest, await city.News("0&ask=a%22b")); var other = await C.NewCity(await Somebody()); Assert.Equal(Refusals.OtherCity, city.Gate.Take((await other.News("0")).Ok)); Assert.Null(city.Gate.Take((await city.News("0")).Ok)); Assert.Equal(Refusals.Banned, city.Join(p, paper));
    }
    [Fact] public async Task SeventyTwoHoursWithoutUs()
    {
        var (p, city, _) = await Ready(); var clock = new Hand(DateTimeOffset.UtcNow); city.Restart(clock); var paper = (await C.Pass(p, city.Id)).Ok.Pass;
        clock.Go(TimeSpan.FromHours(71.9)); Assert.Null(city.Join(p, paper)); clock.Go(TimeSpan.FromHours(0.2)); Assert.Equal(Refusals.PassOld, city.Join(p, paper));
    }
    [Fact] public async Task ClockBack()
    {
        var (p, city, paper) = await Ready(); var clock = new Hand(DateTimeOffset.UtcNow); city.Restart(clock); clock.Go(TimeSpan.FromHours(73)); Assert.Equal(Refusals.PassOld, city.Join(p, paper));
        clock.Set(DateTimeOffset.UtcNow.AddYears(-1)); Assert.Equal(Refusals.PassOld, city.Join(p, paper)); city.Restart(clock); Assert.Equal(Refusals.PassOld, city.Join(p, paper));
        // and a server whose clock was wrong from the start does not lock people out once it has heard from us
        var late = new Hand(DateTimeOffset.UtcNow.AddYears(-1)); var fresh = new City(C, city.Id, city.Key, city.Secret, null, late); await fresh.Listen(); Assert.Null(fresh.Join(p, paper)); late.Go(TimeSpan.FromHours(73)); Assert.Equal(Refusals.PassOld, fresh.Join(p, paper));
    }
    [Fact] public async Task ClockAhead()
    {
        // the server's clock is a year ahead, saved, then put right: the next news make it good again; and while it runs ahead no ban ends early
        var (p, city, paper) = await Ready(); var ahead = new Hand(DateTimeOffset.UtcNow.AddYears(1)); city.Restart(ahead); Assert.Equal(Refusals.PassOld, city.Join(p, paper)); await city.Listen(); Assert.Null(city.Join(p, paper));
        Say.Yes(await C.Ban(p.Account, Stack.Now.AddDays(3))); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, paper)); 
        // the same answer once more, much later, is not the time of now
        var again = (await city.News()).Ok; var hand = new Hand(DateTimeOffset.UtcNow); var third = new City(C, city.Id, city.Key, city.Secret, null, hand); third.Gate.Take(again); hand.Go(TimeSpan.FromHours(73)); third.Gate.Take(again); var last = Signs(again, o => o with { Now = o.Now + 60_000 }); third.Gate.Take(last); Assert.Equal(Refusals.PassOld, third.Join(p, paper));
        third.Restart(hand); third.Gate.Take(last); Assert.Equal(Refusals.PassOld, third.Join(p, paper));      // also not for a server that has just started
        ahead.Set(DateTimeOffset.UtcNow); city.Restart(ahead); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, paper));
    }
    /// <summary>Ours against Microsoft's library: whatever is changed in the paper, we never take what they refuse, and nothing changed is ever good.</summary>
    [Fact] public async Task Oracle()
    {
        var (_, city, paper) = await Ready(); var open = Stack.Book.Of(Kinds.Pass, "k1")!; using var ec = Paper.PublicKey(open)!;
        var rules = new TokenValidationParameters { ValidIssuer = Stack.World, ValidAudience = city.Id, IssuerSigningKey = new ECDsaSecurityKey(ec) { KeyId = "k1" }, ValidAlgorithms = ["ES256"], ValidTypes = [Paper.Kind], ClockSkew = TimeSpan.Zero };
        var theirs = new JsonWebTokenHandler();
        Assert.NotNull(Paper.Read(paper, _ => ec, out _)); Assert.True((await theirs.ValidateTokenAsync(paper, rules)).IsValid);
        var letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.=+/ ";
        Gen.Select(Gen.Int[0, 3], Gen.Int[0, paper.Length - 1], Gen.Int[0, letters.Length - 1]).Sample((how, at, l) =>
        {
            var changed = how switch { 0 => paper[..at] + letters[l] + paper[(at + 1)..], 1 => paper.Remove(at, 1), 2 => paper.Insert(at, letters[l].ToString()), _ => paper[..at] };
            if (changed == paper) return true;
            var ours = Paper.Read(changed, k => k == "k1" ? ec : null, out _) != null; var they = theirs.ValidateTokenAsync(changed, rules).GetAwaiter().GetResult().IsValid;
            return !ours && (they == ours || changed.Length != 0);      // where they are laxer (a second spelling of the last letter) we are not
        }, iter: 3000, threads: 1);
        var p = paper.Split('.');
        foreach (var head in new[] { "{\"alg\":\"none\",\"kid\":\"k1\",\"typ\":\"pass+jwt\"}", "{\"alg\":\"HS256\",\"kid\":\"k1\",\"typ\":\"pass+jwt\"}", "{\"alg\":\"ES256\",\"kid\":\"k1\",\"typ\":\"at+jwt\"}", "{\"alg\":\"ES256\",\"typ\":\"pass+jwt\"}", "null", "[]" })
        {
            var h = Paper.Text(Encoding.UTF8.GetBytes(head));
            foreach (var sig in new[] { p[2], "", Paper.Text(HMACSHA256.HashData(Paper.Bytes(open)!, Encoding.ASCII.GetBytes(h + "." + p[1]))) }) Assert.Null(Paper.Read(h + "." + p[1] + "." + sig, _ => ec, out _));
        }
    }
    [Fact] public async Task LateNews()
    {
        // two answers under way, the older one arrives last: nothing goes back
        var (p, city, paper) = await Ready(); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Unban(p.Account)); var old = (await city.News("0")).Ok; Say.Yes(await C.Ban(p.Account)); var fresh = (await city.News("0")).Ok;
        var rows = Stack.Book.Rows; var number = Stack.Book.Number; var dead = Stack.KeyList(number + 1, rows.Select(k => k.Kid == "k1" ? k with { Withdrawn = true } : k)); var forgets = Stack.KeyList(number + 2, rows);
        Assert.Null(city.Gate.Take(fresh with { Keys = dead })); Assert.Equal(Refusals.NotNewer, city.Gate.Take(old)); Assert.Null(city.Gate.Take(fresh with { Keys = forgets })); city.Restart(); city.Gate.Take(fresh); Assert.Equal(Stack.Read(fresh).Next.ToString(), city.Gate.After); Assert.Equal(Refusals.PassKeyWithdrawn, city.Join(p, paper));
        var third = new City(C, city.Id, city.Key, city.Secret); third.Gate.Take(fresh with { Keys = forgets }); third.Gate.Take(old with { Keys = dead }); Assert.Equal(Refusals.PassKeyWithdrawn, third.Join(p, paper));   // an older list that knows more
        var other = new City(C, city.Id, city.Key, city.Secret); other.Gate.Take(fresh); other.Gate.Take(old); other.Gate.Take(fresh); Assert.Equal(Refusals.Banned, other.Join(p, paper));
    }
    [Fact] public async Task LateKeys()
    {
        // the older list of keys arrives last: the newer one stays; and what no root has signed is no list
        var (p, city, paper) = await Ready(); var now = (await city.News("0")).Ok; var b = Stack.Book; var more = now with { Keys = Stack.KeyList(b.Number + 1, b.Rows.Append(b.Rows[0] with { Kid = "k9", Public = City.NewKey().Open })) };
        city.Gate.Take(more); city.Gate.Take(Signs(now, o => o with { Now = o.Now - 3000 })); Assert.Equal(more.Keys, city.Gate.Memory().Keys.Text);
        var stolen = Stack.SignWith("orders-o1.pem", Kinds.Keys, "root1", JsonSerializer.SerializeToUtf8Bytes(new KeysBody(Stack.World, b.Number + 9, 1, []), Json.Default.KeysBody)); foreach (var bad in new[] { "", "x.y.z", stolen }) { city.Gate.Take(now with { Keys = bad }); Assert.Null(city.Join(p, paper)); }
        var kept = city.Gate.Memory(); Say.Yes(await C.Ban(p.Account)); await city.Listen(); Assert.Empty(kept.Banned);      // what was handed out to be saved does not change under the writer
    }
    [Fact] public async Task PassOfAnotherPlace()
    {
        // a test place signs with other keys and carries another name: worthless here, even if a key were the same
        var (p, city, paper) = await Ready(); var elsewhere = new CityGate(CityGate.Fresh("test-elsewhere", city.Id), TimeProvider.System, city.Open, Stack.Roots); elsewhere.Take((await city.News("0")).Ok);
        var q = elsewhere.Challenge(); Assert.Equal(Refusals.PassKeyUnknown, elsewhere.Check(paper, q, p.Prove(city.Id, q, city.Open), out _));
        // and the same with a key that counts there: its name is looked at too
        var gate = new CityGate(CityGate.Fresh(Stack.World, city.Id), TimeProvider.System, city.Open, Stack.Roots); gate.Take((await city.News("0")).Ok); var body = JsonSerializer.Deserialize(Paper.Bytes(paper.Split('.')[1])!, Json.Default.PassBody)!;
        string By(PassBody x) => Stack.SignWith("pass-k1.pem", Kinds.Pass, "k1", JsonSerializer.SerializeToUtf8Bytes(x, Json.Default.PassBody)); string? Try(string pass) { var n = gate.Challenge(); return gate.Check(pass, n, p.Prove(city.Id, n, city.Open), out _); }
        Assert.Null(Try(By(body))); Assert.Equal(Refusals.PassBad, Try(By(body with { World = "test-elsewhere" })));
    }
    /// <summary>KEY-6: somebody had our key for orders. Once it is withdrawn, nothing he wrote counts any more.</summary>
    [Fact] public async Task StolenOrdersKey()
    {
        var (p, city, paper) = await Ready(); var honest = (await city.News()).Ok; var body = JsonSerializer.Deserialize(Paper.Bytes(paper.Split('.')[1])!, Json.Default.PassBody)!;
        Assert.Null(city.Gate.Take(Signs(honest, o => o with { Life = 1L << 40, Next = 1L << 60, Now = o.Now + 50L * 365 * 86_400_000, Orders = [new(1L << 60, NewsKinds.Gone, body.Person, 1)] }))); Assert.NotNull(city.Join(p, paper)); Assert.Equal((1L << 60).ToString(), city.Gate.After);
        // what is refused leaves nothing behind, and a time at the end of the calendar is no time
        Assert.Equal(Refusals.NotNewer, city.Gate.Take(Signs(honest, o => o with { Life = long.MaxValue, Next = 0, After = 0, Orders = [] }))); Assert.Equal(1L << 40, city.Gate.Memory().Life); Assert.Equal(Refusals.BrokenText, city.Gate.Take(Signs(honest, o => o with { Now = 253402300798000 })));
        // the new key signs already, and his number still stands: then the list that withdraws the old one comes with a player
        using var o2 = ECDsa.Create(ECCurve.NamedCurves.nistP256); var b = Stack.Book; var rows = b.Rows.Append(new("o2", Kinds.Orders, Paper.Text(o2.ExportSubjectPublicKeyInfo()))).ToArray(); var with = Stack.KeyList(b.Number + 1, rows); var without = Stack.KeyList(b.Number + 2, rows.Select(k => k.Kid == "o1" ? k with { Withdrawn = true } : k));
        NewsAnswer New(string keys, OrdersBody o) => new(keys, Signed.Write(Kinds.Orders, "o2", o2, JsonSerializer.SerializeToUtf8Bytes(o, Json.Default.OrdersBody))); var all = await city.Read("0");
        Assert.Equal(Refusals.NotNewer, city.Gate.Take(New(with, all))); Assert.Null(city.Gate.TakeKeys(without)); city.Restart(); Assert.Equal("0", city.Gate.After); Assert.NotNull(city.Join(p, paper));
        Assert.Equal(Refusals.NotNewer, city.Gate.Take(New(without, all)));                                                      // an answer nobody asked for now builds nothing up
        // from the start, in pages; until the last one is there the old counts
        Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Unban(p.Account)); var one = Stack.Read((await city.News()).Ok); Assert.Equal((0, 2), (one.After, one.Orders.Length)); var half = one with { Orders = one.Orders[..1], Next = one.Orders[0].N };
        Assert.Null(city.Gate.Take(New(without, half))); Assert.NotNull(city.Join(p, paper)); Assert.Equal(half.Next.ToString(), city.Gate.After); var two = Stack.Read((await city.News()).Ok); Assert.Single(two.Orders); Assert.Null(city.Gate.Take(New(without, two))); Assert.NotNull(city.Join(p, paper));
        Assert.Null(city.Gate.Take(New(without, Stack.Read((await city.News()).Ok)))); Assert.Null(city.Join(p, paper)); Assert.Equal(two.Next.ToString(), city.Gate.After); city.Restart(); Assert.Equal(two.Next.ToString(), city.Gate.After); Assert.Null(city.Join(p, paper));
        Say.Yes(await C.Ban(p.Account)); Assert.Null(city.Gate.Take(New(without, Stack.Read((await city.News()).Ok)))); Assert.Equal(Refusals.Banned, city.Join(p, paper));
    }
    /// <summary>PASS-8: an answer that was on its way for three days, and the city was started anew meanwhile: our time never goes back.</summary>
    [Fact] public async Task LateAnswerAfterAStart()
    {
        var (p, city, paper) = await Ready(); var answer = (await city.News()).Ok; var hand = new Hand(DateTimeOffset.UtcNow); var third = new City(C, city.Id, city.Key, city.Secret, null, hand); Assert.Null(third.Gate.Take(answer)); Assert.Null(third.Join(p, paper));
        hand.Go(TimeSpan.FromHours(73)); third.Restart(hand); Assert.Null(third.Gate.Take(Signs(answer, o => o with { Now = o.Now + 60_000 }))); Assert.Equal(Refusals.PassOld, third.Join(p, paper));
        // also with the word of a question that was asked long ago
        _ = third.Gate.Question(); var late = (await third.News()).Ok; hand.Go(TimeSpan.FromMinutes(2)); Assert.Null(third.Gate.Take(late)); Assert.Equal(Refusals.PassOld, third.Join(p, paper)); await third.Listen(); Assert.Null(third.Join(p, paper));
        // and when our own clock should go back: once told, time only goes on
        hand.Go(TimeSpan.FromHours(73)); await third.Listen(); Assert.Equal(Refusals.PassOld, third.Join(p, paper));
        // a late answer that names a later time than we were told counts for that alone: no clock turns it back
        third.Restart(hand); await third.Listen(); Assert.Null(third.Join(p, paper)); hand.Go(TimeSpan.FromMinutes(2)); Assert.Null(third.Gate.Take(Signs(answer, o => o with { Now = o.Now + 73L * 3_600_000 }))); Assert.Equal(Refusals.PassOld, third.Join(p, paper)); hand.Go(TimeSpan.FromSeconds(1)); Assert.Equal(Refusals.PassOld, third.Join(p, paper));
    }
    /// <summary>BAN: a clock four minutes ahead of ours ends no ban four minutes early; and a ban until the last day there is does not stop the news.</summary>
    [Fact] public async Task EndsOfBans()
    {
        var (p, city, paper) = await Ready(); Say.Yes(await C.Ban(p.Account, Stack.Now.AddMinutes(3))); var hand = new Hand(Stack.Now.AddMinutes(4)); city.Restart(hand); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, paper)); city.Restart(hand); Assert.Equal(Refusals.Banned, city.Join(p, paper)); await city.Listen(); hand.Go(TimeSpan.FromMinutes(3.1)); Assert.Null(city.Join(p, paper));
        var q = await Somebody(); var his = (await C.Pass(q, city.Id)).Ok.Pass; Say.Yes(await C.Ban(q.Account, DateTimeOffset.MaxValue)); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(q, his)); Assert.Null((await city.Read("0")).Orders[^1].Until);
    }
}

public sealed class Keys(Shared s) : Backend(s)
{
    [Fact] public async Task NewAndWithdrawn()
    {
        await using var o = await Own.Make(); var c = o.C; var p = await c.Enter(Name()); var city = await c.NewCity(p); await city.Listen(); var old = (await c.Pass(p, city.Id)).Ok.Pass; Assert.Null(city.Join(p, old));
        static string Kid(string pass) => JsonDocument.Parse(Paper.Bytes(pass.Split('.')[0])!).RootElement.GetProperty("kid").GetString()!;
        Assert.Throws<InvalidOperationException>(() => o.Stack.NewKey(Kinds.Pass, "k1")); o.Stack.NewKey(Kinds.Pass, "k2"); string fresh = ""; await Later.Until(async () => Kid(fresh = (await c.Pass(p, city.Id)).Ok.Pass) == "k2" && Kid((await c.Pass(p, city.Id)).Ok.Pass) == "k2");
        Assert.Equal(Refusals.PassKeyUnknown, city.Join(p, fresh)); Assert.Null(city.Gate.TakeKeys((await c.Pass(p, city.Id)).Ok.Keys)); Assert.Null(city.Join(p, fresh));      // he brings the list himself: a city that cannot reach us knows the new key too
        Assert.Null(city.Join(p, old));      // both count
        o.Stack.WithdrawKey("k1");
        await Later.Until(async () => { await city.Listen(); return city.Join(p, old) == Refusals.PassKeyWithdrawn; }); Assert.Null(city.Join(p, fresh));
        var before = o.Stack.KeyList(2, [o.Stack.Book.Rows.First(k => k.Kid == "k1") with { Withdrawn = false }, .. o.Stack.Book.Rows.Where(k => k.Kind != Kinds.Pass)]);      // a list from before all this
        o.Stack.NewKey(Kinds.Pass, "k3"); async Task Signs(string kid) => await Later.Until(async () => Kid((await c.Pass(p, city.Id)).Ok.Pass) == kid && Kid((await c.Pass(p, city.Id)).Ok.Pass) == kid); await Signs("k3"); o.Stack.WithdrawKey("k3"); await Signs("k2");
        // one file is cut off: only this key is out, and a list that withdraws another one still counts
        File.WriteAllText(Path.Combine(o.Stack.Keys, "pass-k5.pem"), "-----BEGIN PRIVATE KEY-----"); var l = o.Stack.Book; File.WriteAllText(Path.Combine(o.Stack.Keys, "keys.jws"), o.Stack.KeyList(l.Number + 1, l.Rows.Prepend(new("k5", Kinds.Pass, City.NewKey().Open)))); await Later.Until(async () => (await c.Get<KeysAnswer>("/v1/keys")).Ok.Keys == File.ReadAllText(Path.Combine(o.Stack.Keys, "keys.jws"))); await Signs("k2");
        // the disk takes nothing: a new list counts all the same
        FileStream held = null!; await Later.Until(() => { try { held = new(Path.Combine(o.Stack.Keys, "keys-seen.json.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return Task.FromResult(true); } catch (IOException) { return Task.FromResult(false); } }); /* a copy may hold it in this moment */ o.Stack.NewKey(Kinds.Pass, "k6"); await Signs("k6"); o.Stack.WithdrawKey("k6"); await Signs("k2"); held.Dispose();
        // a key of ours that is not the one in the list is not used
        System.IO.File.Copy(Path.Combine(o.Stack.Keys, "pass-k2.pem"), Path.Combine(o.Stack.Keys, "pass-k4.pem")); var b = o.Stack.Book; File.WriteAllText(Path.Combine(o.Stack.Keys, "keys.jws"), o.Stack.KeyList(b.Number + 1, b.Rows.Prepend(new("k4", Kinds.Pass, City.NewKey().Open)))); await Task.Delay(6000); await Signs("k2");
        // an older list, or one that no root has signed, changes nothing; a copy that starts now takes the one that lies there
        var file = Path.Combine(o.Stack.Keys, "keys.jws"); var good = File.ReadAllText(file); File.WriteAllText(file, "eyJ.x.y"); await Task.Delay(6000); Say.Yes(await c.Pass(p, city.Id)); Assert.Equal(good, (await c.Get<KeysAnswer>("/v1/keys")).Ok.Keys); File.WriteAllText(file, before);
        // what we know of dead keys is damaged: signing goes on while we run, but no start believes the old list
        var seen = Path.Combine(o.Stack.Keys, "keys-seen.json"); var mind = File.ReadAllText(seen); o.Stack.KillAll(); foreach (var bad in new[] { "{}", mind.Replace("\"k1\"", "\"k7\"") }) { File.WriteAllText(seen, bad); await o.Stack.StartAgain(); await Task.Delay(3000); Say.Is(Refusals.TryAgain, await c.Pass(p, city.Id)); o.Stack.KillAll(); }
        // a list by a root that is no longer ours: what it says of dead keys counts, and the list that lies there is taken
        File.WriteAllText(file, good); var rest = "{\"text\":\"x\",\"withdrawn\":[\"k2\"]}"; File.WriteAllText(seen, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rest))) + "\n" + rest);
        await o.Stack.StartAgain(); await Later.Until(async () => (await c.Get<KeysAnswer>("/v1/keys")).Value?.Keys == good); Say.Is(Refusals.TryAgain, await c.Pass(p, city.Id)); o.Stack.KillAll(); File.WriteAllText(file, before);
        File.WriteAllText(seen, mind);
        await o.Stack.StartAgain(); await Later.Until(async () => (await c.Pass(p, city.Id)).No == null); Assert.Equal("k2", Kid((await c.Pass(p, city.Id)).Ok.Pass)); Assert.Equal(good, (await c.Get<KeysAnswer>("/v1/keys")).Ok.Keys);
        // the answer that brings the news also takes the key away that signed all before it: the city asks from the start by itself
        File.WriteAllText(file, good); Say.Yes(await c.Ban(p.Account)); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, fresh)); o.Stack.NewKey(Kinds.Orders, "o2"); o.Stack.WithdrawKey("o1");
        await Later.Until(async () => { foreach (var copy in Stack.Copies) { var a = await c.Get<NewsAnswer>("/v1/news?after=0", city.Auth, copy); if (a.Value == null || Kid(a.Ok.Orders) != "o2") return false; } return true; }); await city.Listen(); Assert.NotEqual("0", city.Gate.After); Assert.Equal(Refusals.Banned, city.Join(p, fresh));
    }
}
