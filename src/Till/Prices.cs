using Online.Contract;
using Online.Shell;

namespace Online.Till;

/// <summary>What he wants to buy: a pack (for one release), or so many coins for so much money.</summary>
public sealed record Deal(string Pack, long Coins, string? Currency, long Cents);

// What coins cost (TILL-16)
public sealed partial class Books
{
    sealed record PriceRow(long No, long Coins, long Amount);
    /// <summary>Only the newest table counts: a currency it leaves out has no price. After a restore a table older than one already sold by is none.</summary>
    const string InForce = "select max(no) from till.price having max(no) >= (select coalesce(max(price_no), 0) from till.orders)";
    public static async Task<string?> TableMissing(Tx t) => await Missing(t) ? "; the newest price table is missing, nothing is sold by price until it is put in again" : null;

    static Task<bool> Missing(Tx t) => t.One<bool>("select coalesce(max(price_no), 0) > (select coalesce(max(no), 0) from till.price) from till.orders");

    /// <summary>What he pays for the smallest step of coins, or why he can buy none.</summary>
    static async Task<(PriceRow? Price, string? No)> PriceFor(Tx t, Buyer? b)
    {
        if (b == null) return (null, Refusals.ShopAway);
        if (b.Locked) return (null, Refusals.BuyerLocked);
        if (await Closed(t, b.Country)) return (null, Refusals.ClosedHere);
        var p = await t.One<PriceRow>("select no, coins, amount from till.price where currency = @Currency and no = (" + InForce + ")", b); return (p, p == null ? Refusals.NoPriceHere : null);
    }
    async Task<(long Coins, long? No)> AtPrice(Tx t, Deal d, Buyer b)
    {
        var (p, no) = await PriceFor(t, b); if (p == null) throw new Refuse(no!, 409);
        if (d.Currency != b.Currency) throw new Refuse(Refusals.PriceChanged, 409);
        if (d.Coins < set.LeastOrder || d.Coins > set.MostOrder || d.Coins % p.Coins != 0) throw new Refuse(Refusals.AmountNotAllowed);
        return d.Cents == d.Coins / p.Coins * p.Amount ? (d.Coins, p.No) : throw new Refuse(Refusals.PriceChanged, 409);
    }
    static async Task<long> InPack(Tx t, Deal d)
    {
        if (await t.One<(long Coins, long Cents)?>("select coins, cents from till.pack where sku = @Pack and for_sale", d) is not { } p) throw new Refuse(Refusals.NoSuchWare, 404);
        return p.Cents == d.Cents ? p.Coins : throw new Refuse(Refusals.PriceChanged, 409);
    }
    public async Task<WaresAnswer> Wares(Tx t, Buyer? buyer)
    {
        var (p, no) = await PriceFor(t, buyer); long Whole(long coins) => coins / p.Coins * p.Coins;
        return new([.. await t.Many<Pack>("select sku, coins, cents from till.pack where for_sale order by coins, sku")], [.. await t.Many<Thing>("select sku, coins, for_sale as forsale from till.thing where shown order by sku")],
            p == null ? null : new(buyer!.Currency, p.Coins, p.Amount, Whole(set.LeastOrder + p.Coins - 1), Whole(set.MostOrder)), no);
    }

    /// <summary>His price, in the currency of the order, of which the tax is a part that never changes. An order from a pack knows no currency.</summary>
    static bool SameMoney(Order o, ShopOrder said) => said.Cents == o.Cents && (o.PriceNo == null || said.Currency == o.Currency && GoodTax(o, said));
    static bool GoodTax(Order o, ShopOrder said) => o.PriceNo == null || said.Tax >= 0 && said.Tax <= said.Cents && (o.Tax ?? said.Tax) == said.Tax;
    /// <summary>The moment of a later word is not when it was charged.</summary>
    static DateTimeOffset? When(ShopOrder said) => said.Charged ?? (said.State == "charged" ? said.At : null);
    static long? TaxOf(Order o, ShopOrder said) => o.PriceNo == null ? null : said.Tax;
}
