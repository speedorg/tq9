using Online.Contract;
using Online.Kit;

namespace Online.Tests;

/// <summary>TILL-22: shown and for sale are two switches, and what has no price or no name in our list never slips through.</summary>
public sealed class TillWares
{
    static async Task<Thing?> Seen(Shopping t, string sku) => (await t.Send<WaresAnswer>("/v1/purse/wares", null, Guid.NewGuid())).Ok.Things.SingleOrDefault(x => x.Sku == sku);

    /// <summary>The hat leaves the sale: still seen, bought by nobody, and whoever has one keeps it. Then it is hidden too. Then somebody deletes it from the list: he keeps it, and staff read its name.</summary>
    [Fact] public async Task ShownButNotSold()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); await t.Bought(kim); Say.Yes(await t.Spend(kim));
        Assert.Equal(new Thing("hat", 300, true), await Seen(t, "hat")); Assert.Empty((await t.State()).Nameless!);
        await o.Stack.Sql("update till.thing set for_sale = false where sku = 'hat'");
        Assert.Equal(new Thing("hat", 300, false), await Seen(t, "hat")); Say.Is(Refusals.NoSuchWare, await t.Spend(kim)); Assert.Equal("hat", Assert.Single((await t.Purse(kim)).Things).Thing);
        await o.Stack.Sql("update till.thing set shown = false where sku = 'hat'"); Assert.Null(await Seen(t, "hat")); Assert.Single((await t.Purse(kim)).Things); Assert.Empty((await t.State()).Nameless!);
        await o.Stack.Sql("delete from till.thing where sku = 'hat'"); Assert.Equal("hat", Assert.Single((await t.Purse(kim)).Things).Thing); Assert.Equal(["hat"], (await t.State()).Nameless!); await TillShared.Sound(t);
    }

    /// <summary>No price: it may be shown, but never sold, whatever the switch says and whatever he offers; and the switch cannot even be set.</summary>
    [Fact] public async Task NoPriceNoSale()
    {
        await using var o = await OwnTill.Make(); var t = o.T; var kim = Guid.NewGuid(); await t.Bought(kim);
        await o.Stack.Sql("insert into till.thing (sku, coins, for_sale) values ('crown', null, false)");
        Assert.Equal(new Thing("crown", null, false), await Seen(t, "crown")); Say.Is(Refusals.NoSuchWare, await t.Spend(kim, "crown")); Say.Is(Refusals.NoSuchWare, await t.Spend(kim, "crown", 0));
        await Assert.ThrowsAnyAsync<Exception>(() => o.Stack.Sql("update till.thing set for_sale = true where sku = 'crown'"));
        await Assert.ThrowsAnyAsync<Exception>(() => o.Stack.Sql("insert into till.thing (sku, coins, for_sale, shown) values ('secret', 5, true, false)"));
        await o.Stack.Sql("insert into till.thing (sku, coins, for_sale, shown) values ('secret', 5, false, false)"); Assert.Null(await Seen(t, "secret")); Say.Is(Refusals.NoSuchWare, await t.Spend(kim, "secret"));
        var p = await t.Purse(kim); Assert.Equal(500, p.Coins); Assert.Empty(p.Things); await TillShared.Sound(t);
    }
}
