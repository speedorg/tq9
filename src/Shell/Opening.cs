namespace Online.Shell;

/// <summary>What a program does with its own acts when a journal is played again after a restore.</summary>
public interface IReplay
{
    /// <summary>What is lost with a lost journal, in words for the person who must decide.</summary>
    string Acts { get; }
    /// <summary>Before the acts: the new life has this number.</summary>
    /// <param name="lost">Acts are lost with a lost journal, now or in a life this database does not know.</param>
    Task NewLife(Tx t, long life, bool lost);
    Task Again(Tx t, Entry act);
    /// <summary>After the acts, still in the same transaction. Returns what a person should know.</summary>
    Task<string> Done(Tx t, bool lost);
}

/// <summary>Opening after a restore (SHELL-5). Run by hand, as its own command, while no copy of the program runs.</summary>
public sealed class Opening(Work work, JournalFile file, Settings set, IReplay own)
{
    public async Task<string> Open(bool journalIsLost)
    {
        var b = set.Books; await using (var c = await work.Db.OpenConnectionAsync()) if (await Steps.Missing(c) is { } steps) return $"steps-missing: {steps}; run them first (Door migrate), nothing was changed";
        if (journalIsLost) try { file.Create(); } catch (IOException) when (file.There) { }         // one that is there is never touched; this also makes a folder that went with its disk
        if (!file.There) { return $"journal-gone: say --journal-is-lost if you know that {own.Acts} since the copy are lost"; }
        var (here, counted, shut) = await work.In(t => t.One<(long, long, string?)>($"select life, beat, why from {b}.gate"));
        var known = (await work.In(t => t.Many<(Guid Id, bool Written)>($"select id, written from {b}.journal"))).ToDictionary(r => r.Id, r => r.Written);
        // only what the database does not know is kept: the journal of years does not fit into memory
        var (ids, fresh, most, beat, last, missed) = (new HashSet<Guid>(), new List<Entry>(), 1L, 0L, 0L, false);
        var damage = new Damage();
        void See(Line? l, string s)
        {
            damage.See(l, s);
            beat = Math.Max(beat, l?.Beat ?? 0); last = Math.Max(last, l?.Life ?? 0); missed |= l?.Lost == true && l.Life > here;
            if (l?.Act is { } a && ids.Add(a.Id)) { most = Math.Max(most, a.No); if (!known.ContainsKey(a.Id)) fresh.Add(a); }
        }
        var end = file.Each(0, See); if (end < 0) return "journal-cut: it got shorter while it was read; nothing was changed";
        // only the end of the line is missing: a line like any other
        var tail = file.Tail(end); if (JournalFile.Of(tail) is { } whole) { See(whole, tail); tail = ""; }
        var lost = known.Count(k => k.Value && !ids.Contains(k.Key));
        if (counted > beat + 1 && !journalIsLost) return $"journal-short: the database counted to {counted}, the journal only to {beat}; say --journal-is-lost if you know that {own.Acts} since then are lost";
        var bad = file.Damaged(damage);
        if (damage.TooMany) return $"journal-damaged: more than {Damage.Most} lines cannot be read; put a good copy of the file there, or move it away and say --journal-is-lost";
        if (bad.New > 0 && !journalIsLost) return $"journal-damaged: {bad.New} lines cannot be read, an act may be in them; say --journal-is-lost if you know that";
        if (here > last && !journalIsLost) return "journal-short: the database knows a later life than the journal; say --journal-is-lost if you know that";
        if (lost > 0 && !journalIsLost) return $"journal-short: {lost} acts of the database are not in it; say --journal-is-lost if you know that";
        // a line cut off in the middle: nobody had an answer for it yet, unless the file was cut. The next line ends it, and the gate must not take it for new damage
        if (tail != "") { damage.See(null, tail); file.Damaged(damage); }
        var life = Math.Max(last, here) + 1; var gone = journalIsLost || missed;
        // a third memory beside the keys, for the day when journal and database are both old, and the clock too
        var third = Path.Combine(set.Keys, "life.txt"); if (File.Exists(third) && long.TryParse(File.ReadAllText(third), out var had)) life = Math.Max(life, had + 1);
        // without a journal nobody knows how many lives there were: the clock gives a number none of them had (seconds since 2026; what is built from it leaves room for 68 years of them)
        if (journalIsLost) life = Math.Max(life, await work.In(t => Task.FromResult((long)(t.Now - new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalSeconds)));
        File.WriteAllText(third, life.ToString());
        file.Append([new Line(Life: life, Bad: damage.All == 0 ? null : damage.Sums, Lost: gone ? true : null)]);                       // first the file: a second try takes the next number
        return await work.In(async t =>
        {
            await t.Do($"select pg_advisory_xact_lock({set.GateLock})");
            // what the database knows and the file does not is written again
            await t.Do($"update {b}.journal set written = (id = any(@ids))", new { ids = ids.ToArray() });
            await own.NewLife(t, life, gone);
            var since = (await t.Many<Guid>($"select id from {b}.journal where id = any(@all)", new { all = fresh.Select(a => a.Id).ToArray() })).ToHashSet(); var n = 0;
            foreach (var a in fresh.Where(a => !since.Contains(a.Id)).OrderBy(a => a.No))
            {
                // two rows can wait for one number: the older copy gave it to somebody else after an earlier restore
                await t.Do($"insert into {b}.journal (id, at, kind, body, written, no) values (@Id, @At, @Kind, @body::jsonb, true, @No)", new { a.Id, a.At, a.Kind, body = a.Body.GetRawText(), a.No });
                t.Replays(a.Id); await own.Again(t, a); n++;
            }
            await t.Do($"select setval(pg_get_serial_sequence('{b}.journal', 'no'), greatest((select max(no) from {b}.journal), @most, 1))", new { most });
            var said = await own.Done(t, gone);
            await t.Do($"update {b}.gate set life = @life, open = true, why = null, beat = @beat, written = @Count", new { life, beat, ids.Count });
            return $"open, life {life}, {n} acts replayed, {said}{(damage.All > bad.All ? "; the last line was cut off in the middle: an act nobody had an answer for, or somebody cut the file" : "")}{(shut == null ? "" : "; it was shut because of " + shut)}";
        }, replaying: true);
    }
}
