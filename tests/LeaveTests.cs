using System.Security.Cryptography;
using System.Text.Json;
using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>He asks to be deleted, has seven days to take it back, and then he is gone (DEL-7 to DEL-9).</summary>
public sealed class Leaving : RestoreBase
{
    static readonly Dictionary<string, string> Seven = new() { ["DeletionDays"] = "7" };
    static Task<Said<DeleteAnswer>> Leave(Client c, Person p) => c.Delete(p);
    static Task<Said<DeletionAnswer>> Word(Client c, string number, string community) => c.Get<DeletionAnswer>($"/v1/deletion?number={number}&community={community}");
    static async Task<(Person P, City City, string Paper)> Guest(Client c, string name) { var city = await c.NewCity(await c.Enter(N("owner"))); var p = await c.Enter(N(name)); var paper = (await c.Pass(p, city.Id)).Ok.Pass; await city.Listen(); Assert.Null(city.Join(p, paper)); return (p, city, paper); }
    static string? Bring(City city, DeletionAnswer a) { Assert.Null(city.Gate.TakeKeys(a.Keys)); return city.Gate.TakeFile(a.Text); }

    [Fact] public async Task HeTakesItBack()
    {
        await using var o = await Own.Make(Seven); var c = o.C; var (p, city, paper) = await Guest(c, "kim");
        // one number and one day, however often and wherever he asks
        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Leave(c, p))); var said = all[0].Ok; Assert.Single(all.Select(a => a.Ok.Number).Distinct()); Assert.InRange(said.On!.Value - o.Stack.Now, TimeSpan.FromDays(6.9), TimeSpan.FromDays(7.1));
        // nothing of him works, and he hears why and until when; but he can look, come in again and log out
        var no = await c.Pass(p, city.Id); Say.Is(Refusals.BeingSettled, no); Assert.Equal(said.Number, no.No!.Case); Assert.True((said.On.Value - no.No.Until!.Value).Duration() < TimeSpan.FromMilliseconds(1)); Say.Is(Refusals.BeingSettled, await c.Register(p, "Mine")); Say.Yes(await c.Me(p));
        await city.Listen(); Assert.Equal(Refusals.BeingSettled, city.Join(p, paper)); city.Restart(); Assert.Equal(Refusals.BeingSettled, city.Join(p, paper)); Say.Is(Refusals.BeingSettled, await Word(c, said.Number!, city.Id));
        Say.Yes(await c.As<Yes>(p, "/v1/logout")); Say.Yes(await c.TryEnter(p)); Say.Yes(await c.Stay(p, said.Number!)); Say.Yes(await c.Stay(p, said.Number!)); Say.Yes(await c.Pass(p, city.Id));
        // a second wish has another number, and the word about the first does nothing for it
        var ask = Guid.NewGuid(); var second = (await c.Delete(p, request: ask)).Ok; var same = Guid.NewGuid(); Assert.Equal(second.Number, (await c.Delete(p, request: same)).Ok.Number); var old = await c.Stay(p, said.Number!); Say.Is(Refusals.NoSuchDeletion, old); Assert.Equal(second.Number, old.No!.Case); Say.Is(Refusals.BeingSettled, await c.Pass(p, city.Id)); Assert.NotEqual(said.Number, second.Number); var first = (await Word(c, said.Number!, city.Id)).Ok; await city.Listen(); Assert.Equal(Refusals.BeingSettled, city.Join(p, paper));
        Assert.Equal(Refusals.NoSuchDeletion, Bring(city, first)); Assert.Equal(Refusals.BeingSettled, city.Join(p, paper));
        // staff can do it for him; the city that hears nothing any more gets the word as a file
        Task<Said<Yes>> Staff(string number) => c.Post<Yes>("/staff/stay", new StaffStayAsk(p.Account, number, "tester")); var other = await Staff("12345"); Say.Is(Refusals.NoSuchDeletion, other); Assert.Equal(second.Number, other.No!.Case); Say.Yes(await Staff(second.Number!));
        // the letter of his second wish arrives once more: it is no third one
        foreach (var late in new[] { ask, same }) Assert.Equal(second.Number, (await c.Delete(p, request: late)).Ok.Number); Say.Yes(await c.Pass(p, city.Id));
        Assert.Null(Bring(city, (await Word(c, second.Number!, city.Id)).Ok)); Assert.Null(city.Join(p, paper)); city.Restart(); Assert.Null(city.Join(p, paper)); await city.Listen(); Assert.Null(city.Join(p, paper));
        // nobody says a word about somebody else's deletion
        var eve = await c.Enter(N("eve")); _ = (await c.Pass(eve, city.Id)).Ok; Say.Is(Refusals.NoSuchDeletion, await c.Stay(eve, second.Number!));
        await c.MoveClock(TimeSpan.FromDays(8)); await Task.Delay(8000); Say.Yes(await c.TryEnter(p)); Assert.Equal(p.Account, (await c.Me(p)).Ok.Account);
    }

    [Fact] public async Task GoneWhenTheDaysAreOver()
    {
        await using var o = await Own.Make(Seven); var c = o.C; var (p, city, paper) = await Guest(c, "eve"); var other = await c.NewCity(await c.Enter(N("owner"))); var number = (await Leave(c, p)).Ok.Number!; await city.Listen();
        await c.MoveClock(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(5)); await Task.Delay(8000); Say.Yes(await c.TryEnter(p)); Say.Is(Refusals.BeingSettled, await c.Pass(p, city.Id));
        // also while no list of cities can be signed
        o.Stack.WithdrawKey("c1"); await c.MoveClock(TimeSpan.FromMinutes(6)); await Later.Until(async () => (await c.Me(p)).Refusal == Refusals.SessionOver, 20); Say.Yes(await c.TryEnter(p)); Assert.NotEqual(p.Account, (await c.Me(p)).Ok.Account);
        Assert.Equal(0, await o.Stack.Ask<long>("select count(*) from door.deletion"));
        // the word is for this city alone, of its own kind, and once gone nothing brings him back
        // he is gone a moment before the journal has it, and until then we do not say so
        await Later.Until(async () => (await Word(c, number, city.Id)).No == null, 20);
        var word = (await Word(c, number, city.Id)).Ok; Say.Is(Refusals.NoSuchDeletion, await Word(c, number, other.Id)); Say.Is(Refusals.NoSuchDeletion, await Word(c, "12345", city.Id)); Assert.Equal(Refusals.OtherCity, Bring(other, word));
        Assert.Equal(Refusals.WrongKey, city.Gate.TakeFile(o.Stack.SignWith("orders-o1.pem", Kinds.Deletion, "o1", Paper.Bytes(word.Text.Split('.')[1])!))); Assert.Single(city.Gate.Memory().Locked!); Assert.Null(Bring(city, word)); city.Restart(); for (var i = 0; i < 2; i++) { var m = city.Gate.Memory(); Assert.Single(m.Gone); Assert.Empty(m.Locked!); await city.Listen(); }
        var orders = (await city.Read("0")).Orders; Assert.Equal([NewsKinds.Locked, NewsKinds.Gone], orders.Select(x => x.Kind)); Assert.All(orders, x => Assert.Equal(number, x.Deletion.ToString()));
    }

    /// <summary>In the very moment his days end he changes his mind: "yes" means he stays, and his city hears the same.</summary>
    [Fact] public async Task InTheLastMoment()
    {
        await using var o = await Own.Make(Seven); var c = o.C; var city = await c.NewCity(await c.Enter(N("owner"))); var all = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => c.Enter(N("p" + i)))); var (people, numbers) = (new Dictionary<string, string>(), new Dictionary<string, string>());
        await Task.WhenAll(all.Select(async p => { var who = (await c.Pass(p, city.Id)).Ok.Person; var n = (await Leave(c, p)).Ok.Number!; lock (people) { people[p.Account] = who; numbers[p.Account] = n; } }));
        await c.MoveClock(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(12)); await Task.WhenAll(all.Select(async p => Say.Yes(await c.TryEnter(p))));
        var stays = await Task.WhenAll(all.Select(async (p, i) => { await Task.Delay(6000 + i * 400); return (P: p, Said: await c.Stay(p, numbers[p.Account])); }));
        await Later.Until(async () => await o.Stack.Ask<long>("select count(*) from door.deletion") == 0, 20); await Task.Delay(1500); var orders = (await city.Read("0")).Orders;
        foreach (var (p, said) in stays)
        {
            var last = orders.Last(x => x.Who == people[p.Account]).Kind; var there = await o.Stack.Ask<long>($"select count(*) from door.account where \"Id\" = '{p.Account}'") == 1;
            Assert.Equal((said.No == null, said.No == null ? NewsKinds.Stays : NewsKinds.Gone), (there, last));
        }
        Assert.Contains(stays, x => x.Said.No == null); Assert.Contains(stays, x => x.Said.No != null);
    }

    [Fact] public async Task TwoRequestsReplayOneLock()
    {
        await using var o = await Own.Make(Seven); var (c, s) = (o.C, o.Stack); var (kim, city, _) = await Guest(c, "kim");
        s.KillAll(); await s.Backup(); await s.StartAgain();
        var requests = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var number = (await c.Delete(kim, request: requests[0])).Ok.Number!;
        Assert.Equal(number, (await c.Delete(kim, request: requests[1])).Ok.Number);
        Say.Yes(await c.Stay(kim, number));
        var live = (await city.Read("0")).Orders;
        Assert.Equal([NewsKinds.Locked, NewsKinds.Stays], live.Select(x => x.Kind));
        s.KillAll(); await s.Restore(); await OpenAgain(o, 3);
        var replay = (await city.Read("0")).Orders;
        // A new life raises the high bits of the number.
        Assert.Equal(live.Select(x => (x.N & uint.MaxValue, x.Kind, x.Who, x.Deletion)), replay.Select(x => (x.N & uint.MaxValue, x.Kind, x.Who, x.Deletion)));
        Say.Yes(await c.TryEnter(kim));
        foreach (var r in requests) Assert.Equal(number, (await c.Delete(kim, request: r)).Ok.Number);
        Say.Yes(await c.Pass(kim, city.Id));
    }

    /// <summary>A copy from before he existed: his wish and its end are in the journal.</summary>
    [Fact] public async Task AWishOutlivesARestore()
    {
        await using var o = await Own.Make(Seven); var (c, s) = (o.C, o.Stack); var city = await c.NewCity(await c.Enter(N("owner"))); var kim = await c.Enter(N("kim")); _ = (await c.Pass(kim, city.Id)).Ok; s.KillAll(); await s.Backup(); await s.StartAgain();
        var lee = await c.Enter(N("lee")); var lees = (await c.Pass(lee, city.Id)).Ok.Person; var his = (await Leave(c, lee)).Ok.Number!; var ann = await c.Enter(N("ann")); var anns = (await c.Pass(ann, city.Id)).Ok.Person; var wish = (await Leave(c, ann)).Ok; Say.Yes(await c.Stay(kim, (await Leave(c, kim)).Ok.Number!)); var hers = (await Leave(c, kim)).Ok; s.KillAll(); await s.Restore(); await OpenAgain(o, 5);
        Say.Yes(await c.TryEnter(kim)); var no = await c.Pass(kim, city.Id); Say.Is(Refusals.BeingSettled, no); Assert.Equal(hers.Number, no.No!.Case); Say.Yes(await c.Stay(kim, hers.Number!)); Say.Yes(await c.Pass(kim, city.Id));
        // whom the copy does not know comes back as himself, can take it back, and is the same person there
        Say.Yes(await c.TryEnter(ann)); Assert.Equal(ann.Account, (await c.Me(ann)).Ok.Account); Assert.Equal(wish.Number, (await Leave(c, ann)).Ok.Number); Say.Yes(await c.Stay(ann, wish.Number!)); Assert.Equal(anns, (await c.Pass(ann, city.Id)).Ok.Person);
        await c.MoveClock(TimeSpan.FromDays(7.1)); await Later.Until(async () => (await city.Read("0")).Orders.Any(x => x.Kind == NewsKinds.Gone && x.Who == lees && x.Deletion.ToString() == his), 20); Say.Yes(await c.TryEnter(kim)); Assert.Equal(kim.Account, (await c.Me(kim)).Ok.Account);
    }

    /// <summary>The journal is lost with everything since the copy. Nobody goes before he had his days again, and his city lets him in when he says that he stays.</summary>
    [Fact] public async Task AWishAndALostJournal()
    {
        await using var o = await Own.Make(Seven); var (c, s) = (o.C, o.Stack); var (kim, city, paper) = await Guest(c, "kim"); var lee = await c.Enter(N("lee")); var leesPaper = (await c.Pass(lee, city.Id)).Ok.Pass; var first = (await Leave(c, kim)).Ok; await s.Sql("update door.deletion set due = due - interval '3 days'"); s.KillAll(); await s.Backup(); await s.StartAgain();
        Say.Yes(await c.Stay(kim, first.Number!)); var his = (await Leave(c, lee)).Ok; await city.Listen(); Assert.Equal(Refusals.BeingSettled, city.Join(lee, leesPaper));
        s.KillAll(); await s.Restore(); File.Delete(s.File.Path); var (code, said) = await s.Open(journalIsLost: true); Assert.True(code == 0, said); foreach (var x in await s.StartAll()) Assert.StartsWith("READY", x);
        await c.MoveClock(TimeSpan.FromDays(6.9)); await Task.Delay(7000); foreach (var p in new[] { kim, lee }) { Say.Yes(await c.TryEnter(p)); Assert.Equal(p.Account, (await c.Me(p)).Ok.Account); }
        Say.Yes(await c.Stay(lee, his.Number!)); await city.Listen(); Assert.Null(city.Join(lee, (await c.Pass(lee, city.Id)).Ok.Pass)); Say.Yes(await c.Stay(kim, first.Number!)); await city.Listen(); Assert.Null(city.Join(kim, (await c.Pass(kim, city.Id)).Ok.Pass));
    }

    /// <summary>He asks for a pass and for his deletion in the same moment: a pass that was given is known to the city that gets the word.</summary>
    [Fact] public async Task PassDuringTheWish()
    {
        await using var o = await Own.Make(Seven); var c = o.C; var city = await c.NewCity(await c.Enter(N("owner"))); var all = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => c.Enter(N("p" + i)))); var got = new List<string>();
        await Task.WhenAll(all.Select(async (p, i) => { var wish = c.Delete(p); await Task.Delay(i % 8); var pass = await c.Pass(p, city.Id); _ = (await wish).Ok; if (pass.No == null) lock (got) got.Add(pass.Ok.Person); else Say.Is(Refusals.BeingSettled, pass); }));
        var told = (await city.Read("0")).Orders.Where(x => x.Kind == NewsKinds.Locked).Select(x => x.Who).ToHashSet(); Assert.All(got, x => Assert.Contains(x, told));
    }

    /// <summary>COMM-4: each part of us says for itself whether it works.</summary>
    [Fact] public async Task EachPartForItself()
    {
        await using var o = await Own.Make(); var (c, s) = (o.C, o.Stack); var city = await c.NewCity(await c.Enter(N("owner"))); var a = (await city.Alive()).Ok; Assert.Equal((true, true, true), (a.Passes, a.Trips, a.Orders));
        s.WithdrawKey("k1"); await Later.Until(async () => { var x = (await city.Alive()).Ok; return !x.Passes && x.Orders && x.Trips; }, 20);
        await s.Sql("update travel.centre set shut = now()"); await Later.Until(async () => { foreach (var copy in Stack.Copies) { var x = (await c.Post<AliveAnswer>("/v1/alive", new AliveAsk(7777, 1, 64, "0.1"), city.Auth, copy)).Ok; if (x.Passes || x.Trips || !x.Orders) return false; } return true; }, 20);
    }
}
