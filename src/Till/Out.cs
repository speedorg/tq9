using Online.Contract;
using Online.Shell;

namespace Online.Till;

// What was taken back, for the cities (OUT)
public sealed partial class Books
{
    /// <summary>OUT-1, 3: something was taken from him, and the cities will hear it. The row of the counter is held until the act is over and is the last thing an act holds: so no number is seen before a lower one, and nobody waits in a circle.</summary>
    static async Task Taken(Tx t, Guid account)
    {
        var n = await t.One<long>("update till.out set last = greatest(last, (select life << 32 from till.gate)) + 1 returning last");
        await t.Do("insert into till.change (n, account, looks, entry, at) values (@n, @account, " + LooksNumber + " + 1, @Entry, @Now)", new { n, account, t.Entry, t.Now });
    }
    /// <summary>His own count, not the common one: two cities could tell by that how much lay in between. The life counts by itself: a program that knows nothing of this may have opened it.</summary>
    const string LooksNumber = "(select greatest(o.first, (select life << 32 from till.gate), (select max(c.looks) from till.change c where c.account = @account)) from till.out o)";
    /// <summary>OUT-3: the journal was lost after he had begun this order: he may have paid and bought a thing with it that only his city still knows.</summary>
    static Task<bool> MaybeWorn(Tx t, long order) => t.One<bool>("select exists (select from till.orders l, till.out o where l.id = @order and l.made <= o.lost)", new { order });
    /// <summary>OUT-2, 3: what was taken back after this number; never past one whose journal line is not written. That he asks from here on says that he has told what came before.</summary>
    public static async Task<OutAnswer> Out(Tx t, long after)
    {
        await t.Do("update till.out set fetched = @after where fetched <> @after", new { after });
        return new([.. (await t.Many<(long N, Guid Account, long Looks)>("""
            select n, account, looks from till.change where n > @after
              and n < coalesce((select min(w.n) from till.change w join till.journal j on j.id = w.entry where not j.written), 9223372036854775807)
            order by n limit 500
            """, new { after })).Select(c => new OutRow(c.N, c.Account.ToString(), c.Looks))]);
    }
    /// <summary>OUT-3: also the changes that nobody knows any more had lower numbers. What was lost is written before the acts are played: a payback among them is told like one that comes afterwards. Whatever our books know at this moment is from before the loss, also when another clock ran ahead of this one.</summary>
    public static Task NewLife(Tx t, long life, bool lost) =>
        t.Do("update till.out set first = @first, last = @first, lost = case when @lost then greatest(@Now, (select max(made) from till.orders), (select max(made) from till.common)) else lost end", new { first = life << 32, lost, t.Now });
}
