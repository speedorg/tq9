using System.Text.Json;
using Online.Communities;
using Online.Contract;
using Online.Door;
using Online.Pass;
using Online.Shell;
using Online.Travel;

namespace Online.Seats;

/// <summary>A code on the screen of one PC; its owner confirms it where he is logged in; the PC fetches a pass for him. He never logs in there (SEAT).</summary>
public sealed class Codes(Accounts accounts, Places places, Passes passes, Trips trips, Signers signers, Settings set)
{
    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5), PassLife = TimeSpan.FromHours(12), Window = TimeSpan.FromMinutes(10);
    public const int MostWrong = 5, AskSeconds = 2;
    const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ", Digits = "23456789";
    const string Row1 = "select id, by, community, player_key as key, pc, life, until, who, num, made, entry from seats.code";
    sealed record Row(Guid Id, Guid By, Guid Community, string Key, string Pc, string Life, DateTimeOffset Until, Guid? Who, long? Num, DateTimeOffset? Made, Guid? Entry);

    static string Mark(string? s) => s is { Length: 32 } && s.All(char.IsAsciiHexDigitLower) ? s : throw new Refuse(Refusals.BadRequest);
    static string New(Chance c)
    {
        var b = c.Bytes(6); char L(int i) => Letters[b[i] % Letters.Length]; char D(int i) => Digits[b[i] % Digits.Length];
        return $"{L(0)}{L(1)}-{L(2)}{L(3)}-{D(4)}{D(5)}";
    }
    /// <summary>As he may have typed it.</summary>
    static string Plain(string? s) => new string([.. (s ?? "").Where(char.IsAsciiLetterOrDigit).Take(7)]).ToUpperInvariant() is { Length: 6 } p ? $"{p[..2]}-{p[2..4]}-{p[4..]}" : "";

    public async Task<SeatCodeAnswer> Show(Tx t, Caller me, SeatCodeAsk a)
    {
        var (pc, life) = (Mark(a.Pc), Mark(a.Life)); using (var k = Paper.PublicKey(a.PlayerKey ?? "")) if (k == null) throw new Refuse(Refusals.BadKey);
        if (!Guid.TryParse(a.Community, out var community) || !await places.Open(t, community)) throw new Refuse(Refusals.NoSuchCommunity, 404);
        await t.Do("delete from seats.code where until <= @Now", new { t.Now }); await t.Do("delete from seats.code where by = @Account and pc = @pc and who is null", new { me.Account, pc });
        for (var i = 0; i < 20; i++)
        {
            var (id, code, until) = (t.Chance.Id(), New(t.Chance), t.Now + CodeLife);
            if (await t.Do("insert into seats.code (id, code, by, community, player_key, pc, life, until) values (@id, @code, @Account, @community, @PlayerKey, @pc, @life, @until) on conflict do nothing",
                new { id, code, me.Account, community, a.PlayerKey, pc, life, until }) == 1) return new(code, id.ToString(), until, AskSeconds);
        }
        throw new Refuse(Refusals.TryAgain, 503) { RetryAfter = 5 };
    }
    /// <summary>The code he typed, held. A wrong one is counted, so this "no" must be written down: it is returned, not thrown (SEAT-2). His account is held alone by the caller, so many at once count one after the other.</summary>
    async Task<(Row? Code, Refuse? No)> Typed(Tx t, Caller me, string? text)
    {
        var first = await t.Many<DateTimeOffset>("select at from seats.wrong where account = @Account and at > @from order by at", new { me.Account, from = t.Now - Window });
        if (first.Count >= MostWrong) throw new Refuse(Refusals.TooMany, 429) { RetryAfter = (int)(first[^MostWrong] + Window - t.Now).TotalSeconds + 1 };
        var r = await t.One<Row>(Row1 + " where code = @code and until > @Now for update", new { code = Plain(text), t.Now });
        // whoever was first sits there: for everybody else the code is gone
        if (r != null && (r.Who == null || r.Who == me.Account)) return (r, null);
        await t.Do("delete from seats.wrong where at <= @from", new { from = t.Now - Window }); await t.Do("insert into seats.wrong (account, at) values (@Account, @Now)", new { me.Account, t.Now });
        return (null, new Refuse(Refusals.NoSuchCode, 404));
    }
    public async Task<(SeatLookAnswer?, Refuse?)> Look(Tx t, Caller me, SeatAsk a)
    {
        var (r, no) = await Typed(t, me, a.Code); if (r == null) return (null, no);
        return (new(r.Community.ToString(), await places.NameOf(t, r.Community) ?? throw new Refuse(Refusals.NoSuchCommunity, 404), r.Until), null);
    }
    public async Task<(Yes?, Refuse?)> Confirm(Tx t, Caller me, SeatAsk a)
    {
        var (r, no) = await Typed(t, me, a.Code); if (r == null) return (null, no); if (r.Who != null) return (new(), null);
        // he who sits there already cannot be his own second player
        if (r.By == me.Account) throw new Refuse(Refusals.BadRequest);
        if (!await places.Open(t, r.Community)) throw new Refuse(Refusals.NoSuchCommunity, 404);
        await trips.NumberThere(t, r.Community, me.Account);
        var num = await t.One<long>("insert into seats.number as n (account, num) select @Account, (life << 32) + 1 from shell.gate on conflict (account) do update set num = greatest(n.num + 1, excluded.num) returning num", me);
        await t.Do("update seats.code set who = @Account, num = @num, made = @Now, until = @until, entry = @Entry where id = @Id", new { me.Account, num, t.Now, t.Entry, until = t.Now + CodeLife, r.Id }); return (new(), null);
    }
    /// <summary>The PC asks every two seconds. The same pass again when an answer was lost: it counts once in the city anyway.</summary>
    /// <returns>Entry: the journal must have it before the paper is given out: nobody plays under a number that a restore could forget.</returns>
    public async Task<(Func<SeatPassAnswer>? Sign, Guid? Entry)> Fetch(Tx t, Caller me, SeatPassAsk a)
    {
        if (!Guid.TryParse(a.Number, out var id) || await t.One<Row>(Row1 + " where id = @id and by = @Account and until > @Now", new { id, me.Account, t.Now }) is not { } r) throw new Refuse(Refusals.NoSuchCode, 404);
        if (r.Who is not { } who) return (null, null);
        // banned or leaving since he said yes: no paper for him
        await accounts.Share(t, [who]); if ((await accounts.Barred(t, [who])).Count > 0) throw new Refuse(Refusals.NoSuchCode, 404);
        if (await places.KeyOf(t, r.Community) is not { } city || !(await passes.As(t, r.Community, [who])).TryGetValue(who, out var person)) throw new Refuse(Refusals.NoSuchCode, 404);
        var until = r.Made!.Value + PassLife; var body = new SeatBody(set.World, r.Community.ToString(), r.Num!.Value, r.Made.Value.ToUnixTimeSeconds(), until.ToUnixTimeSeconds(), person.ToString(), r.Key, r.Pc, r.Life);
        return (() => { var (keys, pass) = signers.Both(Kinds.Seat, JsonSerializer.SerializeToUtf8Bytes(body, Json.Default.SeatBody)); return new(pass, person.ToString(), until, city, keys); }, r.Entry);
    }
    /// <summary>After a restore: a code of the old copy may have been confirmed since.</summary>
    public static Task Restored(Tx t) => t.Do("delete from seats.code");
    public async Task Forget(Tx t, Guid account)
    {
        await t.Do("delete from seats.code where by = @account or who = @account", new { account }); await t.Do("delete from seats.wrong where account = @account", new { account }); await t.Do("delete from seats.number where account = @account", new { account });
    }
}
