using Online.Contract;
using Online.Shell;

namespace Online.Till;

// What the people of one common purchase ask (SHARE). What each act does to the books stands in Shares.cs
public sealed partial class Books
{
    static readonly TimeSpan Fresh72 = TimeSpan.FromHours(72);
    const int MostTogether = 8, MostOpen = 5, SharesAtOnce = 100, SharesADay = 50, AgainAtMost = 20;
    /// <summary>SHARE-7: his coins come back each time, so nothing else would end it: each time leaves lines that all who take part have to read.</summary>
    static async Task NotTooOften(Tx t, Guid account) { if (await t.One<long>("select count(*) from till.spending where account = @account and common is not null and made > @day", new { account, day = t.Now.AddDays(-1) }) >= SharesADay) throw new Refuse(Refusals.TooMany); }
    /// <summary>The common purchase, with the purses of all who take part held. Whoever is not named learns nothing, not even that there is one.</summary>
    static async Task<CommonRow> HeldCommon(Tx t, Guid id, Guid account)
    {
        var who = await Together(t, id); if (!who.Contains(account)) throw new Refuse(Refusals.NotInvited, 403);
        await HoldAll(t, who); return (await Common(t, id))!;
    }

    /// <summary>He has asked this already, or null. Before the shop is asked where he lives: a known request needs nobody.</summary>
    public static async Task<ShareRow?> HadOpened(Tx t, Guid account, Guid request, string thing, Guid place, Guid[] others)
    {
        await Hold(t, account);
        if (await t.One<Guid?>("select id from till.common where opener = @account and request = @request", new { account, request }) is not { } id)
            return await t.One<bool>("select exists (select from till.spending where account = @account and request = @request)", new { account, request }) || await t.Did(request, "again", "account", account) ? throw new Refuse(Refusals.BadRequest) : null;
        var c = (await Common(t, id))!; var who = await t.Many<Guid>("select account from till.common_who where common = @id order by no", new { id });
        return c.Sku == thing && c.Place == place && who.SequenceEqual([account, .. others]) ? await Row(t, id, account) : throw new Refuse(Refusals.BadRequest);
    }
    /// <summary>SHARE-1, 2, 7: who takes part and what each pays is fixed here, and his own share goes in at once.</summary>
    /// <param name="buyer">What the shop said about him just now: the law of his country counts (TILL-24).</param>
    public async Task<ShareRow> Open(Tx t, Guid account, Guid request, string thing, long most, Guid place, Guid[] others, Buyer? buyer)
    {
        Guid[] who = [account, .. others]; if (who.Length is < 2 or > MostTogether || who.Distinct().Count() != who.Length) throw new Refuse(Refusals.BadRequest);
        await HoldAll(t, who); if (await HadOpened(t, account, request, thing, place, others) is { } had) return had;
        if (buyer == null) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 1 };
        if (await Closed(t, buyer.Country, "share")) throw new Refuse(Refusals.ClosedHere, 409);
        if (await t.One<long?>("select coins from till.thing where sku = @thing and for_sale and shown", new { thing }) is not { } price) throw new Refuse(Refusals.NoSuchWare, 404);
        if (price > most) throw new Refuse(Refusals.PriceChanged, 409); if (price < who.Length) throw new Refuse(Refusals.AmountNotAllowed);
        if (await t.One<long>("select count(*) from till.common where opener = @account and state = 'open'", new { account }) >= MostOpen) throw new Refuse(Refusals.TooMany); await NotTooOften(t, account);
        // even: at most one coin between two of them, and the first ones pay it
        ShareOf[] shares = [.. who.Select((w, i) => new ShareOf(w, price / who.Length + (i < price % who.Length ? 1 : 0)))];
        var e = new CommonEntry(t.Chance.Id(), account, request, thing, price, place, shares, t.Chance.Id(), await Pick(t, account, shares[0].Coins, t.Now - Fresh72));
        await t.Journal("common", e); await SetCommon(t, e, t.Now); return await Row(t, e.Id, account);
    }
    /// <summary>He has paid already, or null.</summary>
    public static async Task<ShareRow?> HadJoined(Tx t, Guid account, Guid request, Guid id)
    {
        await Hold(t, account);
        if (await t.One<(Guid? Common, int)?>("select common, 1 from till.spending where account = @account and request = @request", new { account, request }) is { } had) return had.Common == id ? await Row(t, id, account) : throw new Refuse(Refusals.BadRequest);
        if (!(await Together(t, id)).Contains(account)) throw new Refuse(Refusals.NotInvited, 403);
        if (await t.Did(request, "again", "account", account) && await t.Did(request, "again", "common", id)) return await Row(t, id, account);
        return await Pays(t, id, account) ? await Row(t, id, account) : null;
    }
    /// <summary>SHARE-1, 2, 6: his share, from his own coins. With the last one the thing belongs to all of them.</summary>
    /// <param name="most">The share he saw.</param>
    public async Task<ShareRow> Join(Tx t, Guid account, Guid request, Guid id, long most, Buyer? buyer)
    {
        var c = await HeldCommon(t, id, account); if (await HadJoined(t, account, request, id) is { } had)
        {
            if (!await t.One<bool>("select exists (select from till.spending where account = @account and request = @request)", new { account, request }) && !await t.Did(request, "again", "account", account))
            {
                if (await t.One<int>("select again from till.common_who where common = @id and account = @account", new { id, account }) >= AgainAtMost) throw new Refuse(Refusals.TooMany);
                var a = new AgainEntry(account, id); await t.Journal("again", a, request); await SetAgain(t, a);
            }
            return had;
        }
        if (c.State != "open" || c.Until <= t.Now) throw new Refuse(Refusals.ShareOver, 409);
        if (buyer == null) throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 1 };
        if (await Closed(t, buyer.Country, "share")) throw new Refuse(Refusals.ClosedHere, 409);
        if (!await t.One<bool>("select exists (select from till.thing where sku = @Sku and for_sale and shown)", new { c.Sku })) throw new Refuse(Refusals.NoSuchWare, 404);
        var coins = await t.One<long>("select coins from till.common_who where common = @id and account = @account", new { id, account }); if (coins > most) throw new Refuse(Refusals.PriceChanged, 409); await NotTooOften(t, account);
        var e = new JoinedEntry(t.Chance.Id(), id, account, request, await Pick(t, account, coins, t.Now - Fresh72)); await t.Journal("joined", e); await SetJoined(t, e, t.Now); return await Row(t, id, account);
    }
    // ---------------------------------------------------------------- his coins back

    /// <summary>SHARE-3: as long as it is not whole he takes his share out again.</summary>
    public static async Task<ShareRow> Leave(Tx t, Guid account, Guid share)
    {
        await Hold(t, account);
        if (await t.One<(Guid? Common, bool Held, bool Ended)?>("select common, held, ended is not null from till.spending where id = @share and account = @account", new { share, account }) is not ({ } common, var held, var ended)) throw new Refuse(Refusals.NotInvited, 403);
        if (!ended && !held) throw new Refuse(Refusals.ShareOver, 409);
        if (!ended) { var e = new LeftEntry(share, account); await t.Journal("left", e); await SetLeft(t, e, t.Now); }
        return await Row(t, common, account);
    }
    /// <summary>Whoever opened it ends it for all, as long as it is not whole.</summary>
    public static async Task<ShareRow> Close(Tx t, Guid account, Guid id)
    {
        var c = await HeldCommon(t, id, account); if (c.Opener != account) throw new Refuse(Refusals.NotYours, 403);
        if (c.State is "whole" or "ended") throw new Refuse(Refusals.ShareOver, 409);
        if (c.State == "open") { var e = new VoidEntry(id, "closed"); await t.Journal("void", e); await SetVoid(t, e, t.Now); }
        return await Row(t, id, account);
    }
    /// <summary>SHARE-3: seven days are over. Any fifty of them, so that none that cannot be closed stands before the others. Both copies may come to it: whoever holds the purses first does it, the other one finds nothing to do.</summary>
    public static async Task TimeUp(Tx t, Guid id)
    {
        await HoldAll(t, await Together(t, id)); if (await Common(t, id) is not { State: "open" } c || c.Until > t.Now) return;
        var e = new VoidEntry(id, "time"); await t.Journal("void", e); await SetVoid(t, e, t.Now);
    }
    public static Task<List<Guid>> TimesUp(Tx t) => t.Many<Guid>("select id from till.common where state = 'open' and until <= @Now order by random() limit 50", new { t.Now });

    // ---------------------------------------------------------------- what he sees

    /// <summary>SHARE-7: the others by the number of their account: the door makes of it the one under which this community knows them. Nothing about where the coins of somebody come from.</summary>
    static async Task<ShareRow[]> Rows(Tx t, Guid account, string which, object with) =>
        [.. (await t.Many<(Guid Id, Guid Place, string Sku, long Coins, string State, DateTimeOffset Until, bool Mine, Guid Who, long Pays, Guid? Share)>($"""
            select c.id, c.place, c.sku, c.coins, c.state, c.until, c.opener = @account, w.account, w.coins, s.id
            from (select c.*, c.opener = @account or exists (select from till.spending p where p.common = c.id and p.account = @account and p.ended is null) as his from till.common c join till.common_who me on me.common = c.id and me.account = @account where {which}) c
            join till.common_who w on w.common = c.id left join till.spending s on s.common = c.id and s.account = w.account and s.ended is null order by (c.state = 'open') desc, c.his desc, c.made desc, c.id, w.no
            """, with)).GroupBy(x => x.Id).Select(g => (g.First(), g.ToArray())).Select(x => new ShareRow(x.Item1.Id.ToString(), x.Item1.Place.ToString(), x.Item1.Sku, x.Item1.Coins, x.Item1.State, x.Item1.Until, x.Item1.Mine,
                x.Item2.FirstOrDefault(w => w.Who == account).Share?.ToString(), [.. x.Item2.Select(w => new ShareWho(w.Who.ToString(), w.Pays, w.Share != null, w.Who == account))]))];
    static async Task<ShareRow> Row(Tx t, Guid id, Guid account) => (await Rows(t, account, "c.id = @id", new { id, account })).Single();
    /// <summary>The open ones first, and among them those he opened or pays for: invitations of others never push out the one his coins lie in.</summary>
    static Task<ShareRow[]> SharesOf(Tx t, Guid account) => Rows(t, account, "c.state in ('open', 'whole') order by (c.state = 'open') desc, his desc, c.made desc, c.id limit @SharesAtOnce", new { account, SharesAtOnce });
}
