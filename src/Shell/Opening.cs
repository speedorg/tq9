namespace Online.Shell;

/// <summary>What a program does with its own acts when a journal is played again after a restore.</summary>
public interface IReplay
{
    /// <summary>What is lost with a lost journal, in words for the person who must decide.</summary>
    string Acts { get; }
    /// <summary>Before the acts: the new life has this number.</summary>
    Task NewLife(Tx t, long life);
    Task Again(Tx t, Entry act);
    /// <summary>After the acts, still in the same transaction. Returns what a person should know.</summary>
    Task<string> Done(Tx t, bool lost);
}

/// <summary>Opening after a restore (SHELL-5). Run by hand, as its own command, while no copy of the program runs.</summary>
public sealed class Opening(Work work, JournalFile file, Settings set, IReplay own)
{
    public async Task<string> Open(bool journalIsLost)
    {
        var b = set.Books;
        if (journalIsLost) try { file.Create(); } catch (IOException) when (file.There) { }         // one that is there is never touched; this also makes a folder that went with its disk
        if (!file.There) { return $"journal-gone: say --journal-is-lost if you know that {own.Acts} since the copy are lost"; }
        var lines = file.Read().Lines;
        var acts = lines.Where(l => l.Act != null).Select(l => l.Act!).DistinctBy(a => a.Id).OrderBy(a => a.No).ToList();
        var lost = (await work.In(t => t.Many<Guid>($"select id from {b}.journal where written"))).Except(acts.Select(a => a.Id)).Count();
        var (beat, counted) = (lines.Max(l => l.Beat) ?? 0, await work.In(t => t.One<long>($"select beat from {b}.gate")));
        if (counted > beat + 1 && !journalIsLost) return $"journal-short: the database counted to {counted}, the journal only to {beat}; say --journal-is-lost if you know that {own.Acts} since then are lost";
        var bad = file.Damaged();
        if (bad.New > 0 && !journalIsLost) return $"journal-damaged: {bad.New} lines cannot be read, an act may be in them; say --journal-is-lost if you know that";
        if (await work.In(t => t.One<long>($"select life from {b}.gate")) > (lines.Max(l => l.Life) ?? 0) && !journalIsLost) return "journal-short: the database knows a later life than the journal; say --journal-is-lost if you know that";
        if (lost > 0 && !journalIsLost) return $"journal-short: {lost} acts of the database are not in it; say --journal-is-lost if you know that";
        var here = await work.In(t => t.One<long>($"select life from {b}.gate")); var life = Math.Max(lines.Max(l => l.Life) ?? 0, here) + 1;
        var gone = journalIsLost || lines.Any(l => l.Lost == true && l.Life > here);
        // a third memory beside the keys, for the day when journal and database are both old, and the clock too
        var last = Path.Combine(set.Keys, "life.txt"); if (File.Exists(last) && long.TryParse(File.ReadAllText(last), out var had)) life = Math.Max(life, had + 1);
        // without a journal nobody knows how many lives there were: the clock gives a number none of them had (seconds since 2026; what is built from it leaves room for 68 years of them)
        if (journalIsLost) life = Math.Max(life, await work.In(t => Task.FromResult((long)(t.Now - new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds)));
        File.WriteAllText(last, life.ToString());
        file.Append([new Line(Life: life, Bad: bad.All == 0 ? null : bad.All, Lost: gone ? true : null)]);                       // first the file: a second try takes the next number
        return await work.In(async t =>
        {
            await t.Do($"select pg_advisory_xact_lock({set.GateLock})");
            // what the database knows and the file does not is written again
            await t.Do($"update {b}.journal set written = (id = any(@ids))", new { ids = acts.Select(a => a.Id).ToArray() });
            await own.NewLife(t, life);
            var known = (await t.Many<Guid>($"select id from {b}.journal")).ToHashSet(); var n = 0;
            foreach (var a in acts.Where(a => !known.Contains(a.Id)))
            {
                // two rows can wait for one number: the older copy gave it to somebody else after an earlier restore
                await t.Do($"insert into {b}.journal (id, at, kind, body, written, no) values (@Id, @At, @Kind, @body::jsonb, true, @No)", new { a.Id, a.At, a.Kind, body = a.Body.GetRawText(), a.No });
                t.Replays(a.Id); await own.Again(t, a); n++;
            }
            await t.Do($"select setval(pg_get_serial_sequence('{b}.journal', 'no'), greatest((select max(no) from {b}.journal), @most, 1))", new { most = acts.Count == 0 ? 1 : acts[^1].No });
            var said = await own.Done(t, gone);
            await t.Do($"update {b}.gate set life = @life, open = true, why = null, beat = @beat, written = @Count", new { life, beat, acts.Count });
            return $"open, life {life}, {n} acts replayed, {said}";
        }, replaying: true);
    }
}
