using System.Text.Json;
using Online.Bans;
using Online.Communities;
using Online.Contract;
using Online.Deletion;
using Online.Door;
using Online.Pass;
using Online.Shell;

namespace Online.Front;

/// <summary>Opening after a restore (SHELL-5). Run by hand, as its own command, while no copy of the program runs.</summary>
public sealed class Restore(Work work, JournalFile file, Accounts accounts, Places places, Passes passes, Cases cases, Forgetting forgetting, KeyFolder keys)
{
    public async Task<string> Open(bool journalIsLost)
    {
        if (!file.There) { if (journalIsLost) file.Create(); else return "journal-gone: say --journal-is-lost if you know that bans and deletions since the copy are lost"; }
        var lines = file.Read().Lines;
        var acts = lines.Where(l => l.Act != null).Select(l => l.Act!).DistinctBy(a => a.Id).OrderBy(a => a.No).ToList();
        var lost = (await work.In(t => t.Many<Guid>("select id from shell.journal where written"))).Except(acts.Select(a => a.Id)).Count();
        var (beat, counted) = (lines.Max(l => l.Beat) ?? 0, await work.In(t => t.One<long>("select beat from shell.gate")));
        if (counted > beat + 1 && !journalIsLost) return $"journal-short: the database counted to {counted}, the journal only to {beat}; say --journal-is-lost if you know that acts since then are lost";
        var bad = file.Damaged();
        if (bad.New > 0 && !journalIsLost) return $"journal-damaged: {bad.New} lines cannot be read, an act may be in them; say --journal-is-lost if you know that";
        if (await work.In(t => t.One<long>("select life from shell.gate")) > (lines.Max(l => l.Life) ?? 0) && !journalIsLost) return "journal-short: the database knows a later life than the journal; say --journal-is-lost if you know that";
        if (lost > 0 && !journalIsLost) return $"journal-short: {lost} acts of the database are not in it; say --journal-is-lost if you know that";
        var life = Math.Max(lines.Max(l => l.Life) ?? 0, await work.In(t => t.One<long>("select life from shell.gate"))) + 1;
        // a third memory beside the keys, for the day when journal and database are both old, and the clock too
        var last = Path.Combine(keys.Folder, "life.txt"); if (File.Exists(last) && long.TryParse(File.ReadAllText(last), out var had)) life = Math.Max(life, had + 1);
        // without a journal nobody knows how many lives there were: the clock gives a number none of them had (seconds since 2026; news numbers leave room for 68 years of them)
        if (journalIsLost) life = Math.Max(life, await work.In(t => Task.FromResult((long)(t.Now - new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds)));
        File.WriteAllText(last, life.ToString());
        file.Append([new Line(Life: life, Bad: bad.All == 0 ? null : bad.All)]);                       // first the file: a second try takes the next number
        var replayed = await work.In(async t =>
        {
            await t.Do("select pg_advisory_xact_lock(@Lock)", new { Gate.Lock });
            // what the database knows and the file does not is written again
            await t.Do("update shell.journal set written = (id = any(@ids))", new { ids = acts.Select(a => a.Id).ToArray() });
            await places.NewLife(t, life); await passes.Find(t);
            var known = (await t.Many<Guid>("select id from shell.journal")).ToHashSet(); var n = 0;
            foreach (var a in acts.Where(a => !known.Contains(a.Id))) { await Again(t, a); n++; }
            await t.Do("select setval(pg_get_serial_sequence('shell.journal', 'no'), greatest((select max(no) from shell.journal), @most, 1))", new { most = acts.Count == 0 ? 1 : acts[^1].No });
            await accounts.EndEverybody(t);
            await t.Do("update shell.gate set life = @life, open = true, why = null, beat = @beat, written = @Count", new { life, beat, acts.Count });
            return n;
        }, replaying: true);
        return $"open, life {life}, {replayed} acts replayed, everybody logs in again";
    }

    async Task Again(Tx t, Entry a)
    {
        T Of<T>() => a.Body.Deserialize<T>(JournalFile.Form)!;
        // two rows can wait for one number: the older copy gave it to somebody else after an earlier restore
        await t.Do("insert into shell.journal (id, at, kind, body, written, no) values (@Id, @At, @Kind, @body::jsonb, true, @No)", new { a.Id, a.At, a.Kind, body = a.Body.GetRawText(), a.No });
        t.Replays(a.Id);
        switch (a.Kind)
        {
            case "ban": await cases.Set(t, Of<BanEntry>()); break;
            case "free": await cases.Set(t, Of<FreeEntry>()); break;
            case "forget": await forgetting.Set(t, Of<ForgetEntry>()); break;
            case "key": await places.SetKey(t, a.Body.GetProperty("community").GetGuid(), a.Body.GetProperty("hash").GetBytesFromBase64()); break;
            case "close": await places.SetClosed(t, a.Body.GetProperty("community").GetGuid()); break;
            case "withdraw": await passes.SetWithdrawn(t, a.Body.GetProperty("kid").GetString()!); break;
            default: throw new InvalidOperationException($"the journal has an act this program does not know: {a.Kind}");
        }
    }
}
