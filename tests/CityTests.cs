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
        Assert.Equal("127.0.0.1", await Stack.Ask<string>($"select address from communities.alive where community = '{city.Id}'"));
    }
}

public sealed class News(Shared s) : Backend(s)
{
    [Fact] public async Task NothingSkipped()
    {
        var city = await C.NewCity(await Somebody()); var other = await C.NewCity(await Somebody());
        var people = await AtOnce(40, async i => { var p = await C.Enter(Name("n" + i)); return (p, Here: (await C.Pass(p, city.Id)).Ok.Person, There: (await C.Pass(p, other.Id)).Ok.Person); });
        var stop = false; var heard = new List<NewsItem>();
        var reader = Task.Run(async () => { for (var after = "0"; ;) { var last = Volatile.Read(ref stop); var n = (await city.News(after)).Ok; heard.AddRange(n.Items); after = n.Next; if (last) return; } });
        await AtOnce(40, async i => { Say.Yes(await C.Ban(people[i].p.Account)); return 0; }); Volatile.Write(ref stop, true); await reader;
        Assert.Equal(people.Select(p => p.Here).Order(), heard.Select(h => h.Person).Order()); Assert.Equal(Enumerable.Range(1, 40).Select(n => n.ToString()), heard.Select(h => h.N));
        Assert.Equal(people.Select(p => p.There).Order(), (await other.News("0")).Ok.Items.Select(h => h.Person).Order());
        Assert.Equal(heard, (await city.News("0")).Ok.Items); Assert.Empty((await city.News("40")).Ok.Items);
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
        var q = city.Gate.Challenge(); var proof = p.Prove(city.Id, q); Assert.Null(city.Gate.Check(paper, q, proof, out _)); Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, q, proof, out _));   // a proof counts once
        var other = city.Gate.Challenge(); Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, other, proof, out _)); Assert.Equal(Refusals.PassNotHolder, city.Gate.Check(paper, "mine", p.Prove(city.Id, "mine"), out _));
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
        var late = new Hand(DateTimeOffset.UtcNow.AddYears(-1)); var fresh = new City(C, city.Id, city.Key, null, late); await fresh.Listen(); Assert.Null(fresh.Join(p, paper)); late.Go(TimeSpan.FromHours(73)); Assert.Equal(Refusals.PassOld, fresh.Join(p, paper));
    }
    [Fact] public async Task ClockAhead()
    {
        // the server's clock is a year ahead, saved, then put right: the next news make it good again; and while it runs ahead no ban ends early
        var (p, city, paper) = await Ready(); var ahead = new Hand(DateTimeOffset.UtcNow.AddYears(1)); city.Restart(ahead); Assert.Equal(Refusals.PassOld, city.Join(p, paper)); await city.Listen(); Assert.Null(city.Join(p, paper));
        Say.Yes(await C.Ban(p.Account, Stack.Now.AddDays(3))); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, paper)); 
        // the same answer once more, much later, is not the time of now
        var again = (await city.News()).Ok; var hand = new Hand(DateTimeOffset.UtcNow); var third = new City(C, city.Id, city.Key, null, hand); third.Gate.Take(again); hand.Go(TimeSpan.FromHours(73)); third.Gate.Take(again); var last = again with { Now = again.Now.AddMinutes(1) }; third.Gate.Take(last); Assert.Equal(Refusals.PassOld, third.Join(p, paper));
        third.Restart(hand); third.Gate.Take(last); Assert.Equal(Refusals.PassOld, third.Join(p, paper));      // also not for a server that has just started
        ahead.Set(DateTimeOffset.UtcNow); city.Restart(ahead); await city.Listen(); Assert.Equal(Refusals.Banned, city.Join(p, paper));
    }
    /// <summary>Ours against Microsoft's library: whatever is changed in the paper, we never take what they refuse, and nothing changed is ever good.</summary>
    [Fact] public async Task Oracle()
    {
        var (_, city, paper) = await Ready(); var keys = (await C.Get<KeysAnswer>("/v1/keys")).Ok.Keys; using var ec = Paper.PublicKey(keys[0].Public)!;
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
            foreach (var sig in new[] { p[2], "", Paper.Text(HMACSHA256.HashData(Paper.Bytes(keys[0].Public)!, Encoding.ASCII.GetBytes(h + "." + p[1]))) }) Assert.Null(Paper.Read(h + "." + p[1] + "." + sig, _ => ec, out _));
        }
    }
    [Fact] public async Task LateNews()
    {
        // two answers under way, the older one arrives last: nothing goes back
        var (p, city, paper) = await Ready(); Say.Yes(await C.Ban(p.Account)); Say.Yes(await C.Unban(p.Account)); var old = (await city.News("0")).Ok; Say.Yes(await C.Ban(p.Account)); var fresh = (await city.News("0")).Ok;
        city.Gate.Take(fresh with { Keys = [fresh.Keys[0] with { Withdrawn = true }] }); city.Gate.Take(old); city.Gate.Take(fresh with { Keys = [] }); city.Restart(); city.Gate.Take(fresh); Assert.Equal(fresh.Next, city.Gate.After); Assert.Equal(Refusals.PassKeyWithdrawn, city.Join(p, paper));
        var third = new City(C, city.Id, city.Key); third.Gate.Take(fresh); third.Gate.Take(old with { Keys = [old.Keys[0] with { Withdrawn = true }] }); Assert.Equal(Refusals.PassKeyWithdrawn, third.Join(p, paper));   // an old answer that knows more
        var other = new City(C, city.Id, city.Key); other.Gate.Take(fresh); other.Gate.Take(old); other.Gate.Take(fresh); Assert.Equal(Refusals.Banned, other.Join(p, paper));
    }
    [Fact] public async Task LateKeys()
    {
        // two answers with nothing new for the server, the older one arrives last: the newer list of keys stays; and an empty list is no list
        var (p, city, paper) = await Ready(); var now = (await city.News("0")).Ok; var more = now with { Keys = [now.Keys[0], new("k9", now.Keys[0].Public, false)] };
        city.Gate.Take(more); city.Gate.Take(now with { Now = more.Now.AddSeconds(-3) }); Assert.Equal(2, city.Gate.Memory().Keys.Length); city.Gate.Take(now with { Keys = [], Now = more.Now.AddSeconds(1) }); Assert.Null(city.Join(p, paper));
        var kept = city.Gate.Memory(); Say.Yes(await C.Ban(p.Account)); await city.Listen(); Assert.Empty(kept.Banned);      // what was handed out to be saved does not change under the writer
    }
    [Fact] public async Task PassOfAnotherPlace()
    {
        // a test place signs with other keys and carries another name: worthless here, even if a key were the same
        var (p, city, paper) = await Ready(); var elsewhere = new CityGate(CityGate.Fresh("test-elsewhere", city.Id), TimeProvider.System); elsewhere.Take((await city.News("0")).Ok);
        var q = elsewhere.Challenge(); Assert.Equal(Refusals.PassBad, elsewhere.Check(paper, q, p.Prove(city.Id, q), out _));
    }
}

public sealed class Keys(Shared s) : Backend(s)
{
    [Fact] public async Task NewAndWithdrawn()
    {
        await using var o = await Own.Make(); var c = o.C; var p = await c.Enter(Name()); var city = await c.NewCity(p); await city.Listen(); var old = (await c.Pass(p, city.Id)).Ok.Pass; Assert.Null(city.Join(p, old));
        static string Kid(string pass) => JsonDocument.Parse(Paper.Bytes(pass.Split('.')[0])!).RootElement.GetProperty("kid").GetString()!;
        Say.Is(Refusals.BadRequest, await c.Post<Yes>("/staff/withdraw-key", new WithdrawAsk("k7", "tester")));      // a slip of the pen is no "yes"
        await Assert.ThrowsAsync<InvalidOperationException>(() => o.Stack.NewPassKey("k1")); await o.Stack.NewPassKey("k2"); string fresh = ""; await Later.Until(async () => Kid(fresh = (await c.Pass(p, city.Id)).Ok.Pass) == "k2" && Kid((await c.Pass(p, city.Id)).Ok.Pass) == "k2");
        Assert.Equal(Refusals.PassKeyUnknown, city.Join(p, fresh)); await city.Listen(); Assert.Null(city.Join(p, fresh)); Assert.Null(city.Join(p, old));      // both count
        Say.Yes(await c.Post<Yes>("/staff/withdraw-key", new WithdrawAsk("k1", "tester")));
        await Later.Until(async () => { await city.Listen(); return city.Join(p, old) == Refusals.PassKeyWithdrawn; }); Assert.Null(city.Join(p, fresh));
        Assert.Contains(o.Stack.File.Read().Lines, l => l.Act?.Kind == "withdraw");
    }
}
