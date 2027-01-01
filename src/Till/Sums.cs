using Online.Contract;
using Online.Shell;
using System.Globalization;

namespace Online.Till;

// What the shop took in a month: our orders beside the lines of its report (TILL-19)
public sealed partial class Books
{
    /// <summary>Did our books know this payback, or this odd word, before we read it?</summary>
    public static Task<bool> Knew(Tx t, ShopOrder said) => t.One<bool>("""
        select exists (select from till.orders where id = @id and (state = 'back' or @BackCents > 0 and part_cents >= @BackCents)) or exists (select from till.doubt where order_id = @id and starts_with(word || ' ', @word))
        """, new { id = long.TryParse(said.Order, out var id) ? id : 0, said.BackCents, word = $"{(said.State.Length > 40 ? said.State[..40] : said.State)} {said.Cents} {said.BackCents} " });
    /// <summary>The line of the report as it was said, before anybody tries to book it: what we cannot book stands in the shop's sums too.</summary>
    public static async Task Note(Tx t, ShopOrder said)
    {
        var none = said.State is "none" or "begun" or "failed"; DateTimeOffset? first = said.State is "charged" or "part" or "back" ? said.At : null;
        // a word we do not know takes no money out of the month in which it was charged
        await t.Do("""
            insert into till.said (order_no, country, currency, cents, tax, back, charged, at) values (@No, @Country, @Currency, @Cents, @Tax, @BackCents, coalesce(@Charged::timestamptz, (select charged_at from till.orders where id = @id and not @none), @first::timestamptz), @At)
            on conflict (order_no) do update set country = excluded.country, currency = excluded.currency, cents = excluded.cents, tax = excluded.tax, back = excluded.back,
                charged = case when @none then null else coalesce(@Charged::timestamptz, said.charged, excluded.charged) end, at = excluded.at
              where excluded.at >= said.at or said.at > @Now
            """, new { id = long.TryParse(said.Order, out var id) ? id : 0, No = id > 0 ? id.ToString() : Plain(said.Order), Country = Plain(said.Country) ?? "", Currency = Plain(said.Currency) ?? "", said.Cents, Tax = said.Tax ?? 0, said.BackCents, Charged = none ? null : said.Charged, first, said.At, none, t.Now });
    }

    const string OurNumber = "^[0-9]{1,18}$";
    /// <summary>Money that went back stands in the month in which it was taken. Different currencies are never added. What an old order of ours does not know (country, currency, tax, time) is taken from the report, and what the shop does not name from our order.</summary>
    public static async Task<SumsAnswer> Sums(Tx t, string? month)
    {
        if (month?.Length != 7 || !DateTimeOffset.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var from) || from.Year is < 2000 or > 9000) throw new Refuse(Refusals.BadRequest);
        // a wrong number of the shop may be as large as numbers go: the sum then stops at the largest, and the difference is seen all the same
        static string Sum(string of) => $"greatest(least(sum({of}), 9223372036854775807), -9223372036854775808)::bigint";
        return new(month, await t.One<DateTimeOffset?>("select report_to from till.sales"), [.. (await t.Many<SumLine>($"""
            with one as (select no, country, currency, sum(cents) as cents, sum(tax) as tax, sum(back) as back, sum(shop_cents) as shop_cents, sum(shop_tax) as shop_tax, sum(shop_back) as shop_back from (
                select o.id::text as no, coalesce(o.country, s.country, '') as country, coalesce(o.currency, s.currency, '') as currency, o.cents, coalesce(o.tax, s.tax, 0) as tax,
                    case state when 'back' then o.cents else part_cents end as back, 0 as shop_cents, 0 as shop_tax, 0 as shop_back
                  from (select * from till.orders where charged_at >= @from and charged_at < @to and state in ('paid', 'back')
                    union all select b.* from till.orders b left join till.said w on w.order_no = b.id::text where b.charged_at is null and b.state in ('paid', 'back') and coalesce(w.charged, b.made) >= @from and coalesce(w.charged, b.made) < @to) o
                  left join till.said s on s.order_no = o.id::text
                union all select s.order_no, coalesce(nullif(s.country, ''), o.country, ''), coalesce(nullif(s.currency, ''), o.currency, ''), 0, 0, 0, s.cents, s.tax, s.back
                  from till.said s left join till.orders o on o.id = case when s.order_no ~ '{OurNumber}' then s.order_no::bigint end where s.charged >= @from and s.charged < @to) x group by no, country, currency)
            select country, currency, {Sum("cents")} as charged, {Sum("tax")} as tax, {Sum("back")} as back, {Sum("shop_cents")} as shopcharged, {Sum("shop_tax")} as shoptax, {Sum("shop_back")} as shopback,
              coalesce((array_agg(no order by no) filter (where (cents, tax, back) is distinct from (shop_cents, shop_tax, shop_back)))[1:50], array[]::text[]) as which
            from one group by country, currency order by country, currency
            """, new { from, to = from.AddMonths(1) })).Select(l => new SumRow(l.Country, l.Currency, l.Charged, l.Tax, l.Back, l.ShopCharged, l.ShopTax, l.ShopBack, l.Which))]);
    }

    /// <summary>A row as the database gives it: a list among its columns fits only a property, not the constructor of <see cref="SumRow"/>.</summary>
    sealed class SumLine
    {
        public string Country { get; init; } = ""; public string Currency { get; init; } = ""; public string[] Which { get; init; } = [];
        public long Charged { get; init; } public long Tax { get; init; } public long Back { get; init; } public long ShopCharged { get; init; } public long ShopTax { get; init; } public long ShopBack { get; init; }
    }
}
