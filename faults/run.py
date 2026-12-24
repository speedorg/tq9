#!/usr/bin/env python3
"""Planted faults: does a test really notice when a promise is broken?
run.py <folder with a built checkout> [text in the name] [how many at once] [part/of]
Each fault is made in a copy of the sources, built there, and the named tests must FAIL. Nothing of this is in the program itself."""
import os, re, shutil, subprocess, sys, time, glob
from concurrent.futures import ThreadPoolExecutor, as_completed

D = 'src/Door/'; T = 'src/Till/'; V = 'src/Door/Travel/'; S = 'src/Contract/Signed.cs'; C = 'src/Contract/CityGate.cs'
FAULTS = [  # line of SPEC, name, tests that must fail, [(file, old, new)]
 ('-', 'nothing', ['Restore', 'Kill1.', 'Replay1.', 'Bans.', 'Door.', 'Pass.'], []),   # the same way without a fault: nothing may fail
 ('SHELL-1', 'yesBeforeCommit', ['Kill1.'], [('src/Shell/Work.cs', 'await using var c = await db', 'var c = await db'), ('src/Shell/Work.cs', 'await using var t = await c.Begin', 'var t = await c.Begin'),
    ('src/Shell/Work.cs', 'using (Trace.StartActivity("commit")) await t.CommitAsync(CancellationToken.None);', '_ = Task.Run(async () => { await Task.Delay(3); await t.CommitAsync(); await c.DisposeAsync(); });')]),
 ('SHELL-2', 'yesBeforeJournal', ['Journal.AwaySaysSo'], [('src/Shell/Web.cs', 'return await h.Of<Gate>().Push(mine) ? r', 'return await h.Of<Gate>().Push(mine) || true ? r')]),
 ('SHELL-2', 'writtenBeforeFile', ['Kill1.', 'Kill2.'], [('src/Shell/Journal.cs', '                read = file.Append(due.Select(', '                late = () => file.Append(due.Select('), ('src/Shell/Journal.cs', 'JsonDocument.Parse(d.Body).RootElement))));', 'JsonDocument.Parse(d.Body).RootElement))).ToList());'),
    ('src/Shell/Journal.cs', '        long? told = null;', '        long? told = null; Action? late = null;'), ('src/Shell/Journal.cs', '            await t.CommitAsync();\n            Interlocked', '            await t.CommitAsync(); if (late != null) { Thread.Sleep(40); late(); }\n            Interlocked')]),
 ('SHELL-4', 'opensAnyway', ['Restore.WholeStory'], [('src/Shell/Journal.cs', 'var why = wrong ?? await Misfit(c, t, row);', 'var why = wrong ?? await Misfit(c, t, row); if (why == "old-copy") why = null;')]),
 ('SHELL-4', 'looksOnlyAtTheBeat', ['RestoreQuiet.ActsThat'], [('src/Shell/Journal.cs', 'if (both < inFile.Count) return', 'if (both < 0) return')]),
 ('SHELL-5', 'opensWithACutJournal', ['Restore'], [('src/Shell/Opening.cs', 'if (counted > beat + 1 && !journalIsLost)', 'if (counted < 0)')]),
 ('KEY-3', 'withdrawnComesBack', ['Signs.OnlyARoot'], [('src/Contract/Signed.cs', '!withdrawn.Contains(kid) && rows.TryGetValue(kid, out var k)', 'rows.TryGetValue(kid, out var k) && !k.Withdrawn')]),
 ('SHELL-5', 'countsTwice', ['RestoreQuiet.ActsThat'], [('src/Shell/Opening.cs', 'set written = (id = any(@ids))"', 'set written = false where id <> all(@ids)"')]),
 ('BAN-4', 'unbanTakesTheLoginsBan', ['Bans.UnbanOf', 'Bans.ShorterBan'], [(D+'Door/Accounts.cs', 'select distinct hash from door.shut_by where account = @account', 'select hash from door.gone_account where account = @account union select hash from door.shut_by where account = @account'), (D+'Door/Accounts.cs', 'delete from door.shut_by where hash = @hash and account = @account', 'delete from door.shut_by where hash = @hash and @account is not null')]),
 ('BAN-4', 'banCountsAgain', ['Bans.LateBan'], [(D+'Bans/Cases.cs', 'if (await t.Did(c, "ban", "account", account)) return new();', 'if (await t.One<Guid?>("select id from bans.ban_case where id = @c", new { c }) != null) return new(); if (await t.Did(c, "ban", "account", account)) c = Guid.NewGuid();')]),
 ('BAN-5', 'shorterBanWins', ['Bans.ShorterBan'], [(D+'Door/Accounts.cs', 'order by until desc, case_id', 'order by until, case_id')]),
 ('PASS-5', 'forgetsOldKeys', ['Pass.NewKeyKeeps'], [(D+'Pass/Passes.cs', '// every key he ever showed: passes with an older one are still good for 72 hours', 'await t.Do("delete from pass.player_key where person = @mine", new { mine });')]),
 ('KEY-2', 'olderListWins', ['Signs.OnlyARoot'], [(S, 'if (body.Number <= Number) return Refusals.NotNewer;', '')]),
 ('KEY-3', 'olderListSaysNothing', ['Signs.OnlyARoot', 'Pass.LateNews'], [(S, 'foreach (var k in body.Keys.Where(k => k.Withdrawn)) withdrawn.Add(k.Kid);', 'if (body.Number > Number) foreach (var k in body.Keys.Where(k => k.Withdrawn)) withdrawn.Add(k.Kid);')]),
 ('KEY-2', 'anyKeyMakesLists', ['Signs.OnlyARoot'], [(S, 'roots.TryGetValue(kid, out var r) ? r : null', 'roots.TryGetValue(kid, out var r) ? r : Of(Kinds.Orders, kid)')]),
 ('KEY-1', 'anyKind', ['Signs.EachKind'], [(S, ' && k.Kind == kind ?', ' ?')]),
 ('KEY-1', 'doubleNames', ['Signs.BrokenTexts'], [(S, 'if (!Once(h) || !Once(b)) return null;', '')]),
 ('KEY-1', 'othersText', ['Signs.EachKind', 'Pass.NothingMissing'], [(S, 'return aud == community ? body : null;', 'return body;')]),
 ('KEY-1', 'anyMethod', ['Signs.BrokenTexts'], [(S, ' || head.Alg != Paper.Method) return null;', ') return null;')]),
 ('KEY-4', 'signsWithADeadKey', ['Keys.NewAnd'], [(D+'Door/Signers.cs', ' && !book.Withdrawn(k.Kid)))', '))'), (S, '!withdrawn.Contains(kid) && rows', 'rows')]),
 ('KEY-4', 'keyNotCompared', ['Keys.NewAnd'], [(D+'Door/Signers.cs', 'if (Paper.Text(key.ExportSubjectPublicKeyInfo()) == k.Public)', 'if (key.KeySize > 0)')]),
 ('KEY-3', 'aStartForgets', ['Keys.NewAnd'], [(D+'Door/Signers.cs', 'if (!System.IO.File.Exists(seen)) return true;', 'if (seen != "") return true;')]),
 ('KEY-4', 'oneFileStopsAll', ['Keys.NewAnd'], [(D+'Door/Signers.cs', 'try { key = folder.Pem(name); } catch (Exception e) when (e is InvalidOperationException or', 'try { key = folder.Pem(name); } catch (Exception e) when (e is')]),
 ('KEY-6', 'theThiefsWordStays', ['Pass.StolenOrdersKey'], [('src/Contract/CityGate.cs', 'bool Doubt => m.By != null', 'bool Doubt => false && m.By != null')]),
 ('KEY-2', 'oneKeyTwoNames', ['Signs.OnlyARoot'], [(S, ' || body.Keys.Select(k => k.Public).Distinct().Count() != body.Keys.Length', '')]),
 ('KEY-1', 'halfTexts', ['Signs.BrokenTexts'], [(S, '[property: JsonRequired] long After', 'long After')]),
 ('KEY-1', 'lettersThatAreNone', ['Signs.BrokenTexts'], [(S, 'catch (Exception e) when (e is JsonException || e is InvalidOperationException) { return null; }', 'catch (JsonException) { return null; }')]),
 ('PASS-8', 'fourMinutesEarly', ['Pass.EndsOfBans'], [('src/Contract/CityGate.cs', '(Said() ?? now - Slack)', 'now')]),
 ('PASS-8', 'anyAnswerSetsTheClock', ['Pass.LateAnswer'], [(C, 'asked != "" && o.Ask == asked && pc.GetElapsedTime(askedAt) < AnswerLife;', 'true;')]),
 ('PASS-8', 'ourTimeGoesBack', ['Pass.LateAnswer'], [(C, 'ran > now ? ran : now', 'ran > now ? now : now')]),
 ('PASS-8', 'lateTimeIsForgotten', ['Pass.LateAnswer'], [(C, 'if (fresh || Said() is { } t && now > t)', 'if (fresh)')]),
 ('TRIP-9', 'lifeComesBack', ['Trips.CityPutBack'], [(V+'Stays.cs', 'select exists (select from travel.life where community = @me and life = @life)', 'select @me is null and @life is null')]),
 ('TRIP-9', 'anyBeforeWill', ['Trips.CityPutBack'], [(V+'Stays.cs', 'if (now != null && before != now || ', 'if (')]),
 ('TRIP-12', 'partOfAnotherMoment', ['Trips.ManyParts', 'Trips.CityPutBack'], [('src/Contract/Trips.cs', 'p.Revision != Revision || ', ''), (V+'Stays.cs', 'and revision = @revision and part', 'and part')]),
 ('TRIP-13', 'numberNotLogged', ['TripsAlone.OnlyTheJournalKnows'], [(V+'Rows.cs', 'await passes.Keep(t, n.Community, n.Account, n.Person); break;', 'break;')]),
 ('TRIP-13', 'twoFirstNumbers', ['Trips.FirstVisitIsATrip'], [('src/Door/Pass/Passes.cs', 'select pg_advisory_xact_lock(hashtextextended(@key, 7))', 'select pg_sleep(0.1), @key')]),
 ('TRIP-13', 'whyForAll', ['Trips.NotWelcome'], [(V+'Trips.cs', 'where by = @By and id = @Id and why is not null order', 'where by = @By and id = @Id order')]),
 ('TRIP-13', 'turnedNotLogged', ['TripsAlone.OnlyTheJournalKnows'], [(V+'Rows.cs', 'if (e.Turned?.First', 'if (!t.Replaying && e.Turned?.First')]),
 ('TRIP-12', 'sumNotLookedAt', ['Trips.CityPutBack'], [('src/Contract/Trips.cs', ' && SumOf(whole) == Sum ?', ' ?')]),
 ('DEL-7', 'lockedMayPlay', ['Leaving.HeTakes'], [(D+'Door/Accounts.cs', 'if (!settling && await', 'if (r.Stamp == "" && await')]),
 ('DEL-7', 'gateLetsTheLockedIn', ['Leaving.HeTakes'], [(C, 'if (locked.ContainsKey(body.Person)) return Refusals.BeingSettled;', '')]),
 ('DEL-7', 'oldWordOpens', ['Leaving.HeTakes'], [(C, 'out var n) && n == deletion && locked.Remove(who)', 'out var n) && locked.Remove(who)'), (C, 'out var n) && n == d.Deletion)', 'out var n))')]),
 ('DEL-7', 'looksBeforeItHolds', ['Leaving.PassDuring'], [(D+'Door/Accounts.cs', '        var r = await t.One<Row>($', '        var early = await t.One<(long Id, DateTimeOffset Due)?>("select id, due from door.deletion where account = @Account", who); var r = await t.One<Row>($'), (D+'Door/Accounts.cs', 'await t.One<(long Id, DateTimeOffset Due)?>("select id, due from door.deletion where account = @Account", who) is { } d)', 'early is { } d)')]),
 ('DEL-7', 'lateWishIsNew', ['Leaving.HeTakes'], [(D+'Deletion/Forgetting.cs', 'if (!await t.Did(request, "lock", "account", account))\n', 'if (request != Guid.Empty)\n'), (D+'Deletion/Forgetting.cs', 't.Journal("lock", e, request);', 't.Journal("lock", e);'), (D+'Deletion/Forgetting.cs', 'Of(d)), request); return', 'Of(d))); return')]),
 ('DEL-7', 'staysWhateverIsOpen', ['Leaving.HeTakes'], [(D+'Deletion/Forgetting.cs', 'if (d != null && d.Id != n) throw', 'if (d != null && d.Id < 0) throw'), (D+'Deletion/Forgetting.cs', 'new StayEntry(account, n, d == null', 'new StayEntry(account, d?.Id ?? n, d == null')]),
 ('DEL-7', 'sameWishNotLogged', ['Leaving.HeTakes'], [(D+'Deletion/Forgetting.cs', 'await t.Journal("lock", new LockEntry(account, d.Id, d.Due, d.Hashes, Of(d)), request); return', 'return')]),
 ('DEL-7', 'anybodysNumber', ['Leaving.HeTakes'], [(D+'Deletion/Forgetting.cs', '!there || await places.OfAnother', '!there || false && await places.OfAnother')]),
 ('TRIP-13', 'bannedMayGo', ['Trips.BannedGoes'], [(V+'Trips.cs', 'no == null ? await Barred(t, all) : [];', 'Array.Empty<Turned1>();')]),
 ('TRIP-13', 'bannedMeanwhile', ['Trips.BannedGoes'], [(V+'Trips.cs', 'if (turned.Length == 0) turned = await Barred', 'if (turned.Length < 0) turned = await Barred')]),
 ('DEL-8', 'lostJournalKeepsTheDay', ['Leaving.AWishAnd'], [(D+'Front/Restore.cs', 'if (lost) await forgetting.JournalLost(t); ', '')]),
 ('DEL-8', 'comesBackAsAnother', ['Leaving.AWishOut'], [(D+'Deletion/Forgetting.cs', 'if (t.Replaying) { foreach', 'if (e.Deletion == 0) { foreach')]),
 ('DEL-8', 'waitsForTheList', ['Leaving.GoneWhen'], [(D+'Program.cs', 'for (var i = 0; i < 100 && gate.Open && await', 'if (gate.Open) await work.In(async t => { await places.MakeList(t); return 0; }, stop: stop); for (var i = 0; i < 100 && gate.Open && await')]),
 ('TRIP-9', 'firstLifeNotLogged', ['TripsAlone.OnlyTheJournalKnows'], [(V+'Trips.cs', 'var e = new LifeEntry(me, said, null); await t.Journal("life", e); await', 'var e = new LifeEntry(me, said, null); await')]),
 ('TRIP-9', 'firstWordsNotHeld', ['Trips.TwoFirstWords'], [(V+'Trips.cs', 'await Lock(t, [me]); (now, lives) = await t.One<(Guid?, int)>("select life, lives from travel.world where community = @me", new { me });', 'await Task.Delay(20);'), (V+'Rows.cs', 'where community = @Community and life is null and lives = 1", e) == 1', 'where community = @Community", e) == 1')]),
 ('DEL-8', 'doesNotLookAgain', ['Leaving.InThe'], [(D+'Deletion/Forgetting.cs', '        await accounts.Reach(t, account);\n        // read again', '        await Task.Delay(700); await accounts.Reach(t, account);\n        // read again'), (D+'Deletion/Forgetting.cs', 'if (await accounts.Leaving(t, account) is not { } d || d.Due > t.Now) return true;', 'var d = await accounts.Leaving(t, account) ?? new Leaving { Account = account, Id = 1 };')]),
 ('DEL-8', 'restoreForgetsTheWish', ['Leaving.AWish'], [(D+'Front/Restore.cs', 'case "lock": await forgetting.Set(t, Of<LockEntry>()); break;', 'case "lock": break;')]),
 ('DEL-8', 'wishNeedsHisAccount', ['Leaving.AWish'], [(D+'Deletion/Forgetting.cs', 'if (await Forget(t, account, close: true)) return true;', 'await Forget(t, account, close: true); if (d.Id != 0) return true;')]),
 ('DEL-8', 'aDayEarly', ['Leaving.GoneWhen'], [(D+'Door/Accounts.cs', 'where due <= @Now order by random()', "where due <= @Now + interval '1 day' order by random()"), (D+'Deletion/Forgetting.cs', '|| d.Due > t.Now) return true;', ') return true;')]),
 ('DEL-9', 'fileForAnyDeletion', ['Leaving.HeTakes'], [(C, 'return Refusals.NoSuchDeletion;', 'return null;')]),
 ('COMM-4', 'saysAlwaysWorks', ['Leaving.EachPart'], [(D+'Front/Requests.cs', 'Passes = s.Can(Kinds.Pass)', 'Passes = true')]),
 ('PASS-8', 'answersNeverGetOld', ['Pass.LateAnswer'], [(C, ' && pc.GetElapsedTime(askedAt) < AnswerLife;', ';')]),
 ('KEY-6', 'theOldGoesAtOnce', ['Pass.StolenOrdersKey'], [(C, 'if (o.Next == o.After) { m = anew.m;', 'if (o.Next != -1) { m = anew.m;')]),
 ('COMM-7', 'holesWithinAnAnswer', ['Pass.NothingMissing'], [(C, 'return o.Next == n;', 'return true;')]),
 ('KEY-3', 'oldRootStopsAll', ['Keys.NewAnd'], [(D+'Door/Signers.cs', '{ book.Learn(m); return true; }', '{ book.Learn(m); return book.Text != ""; }')]),
 ('KEY-3', 'aDamagedMindIsEmpty', ['Keys.NewAnd'], [(D+'Door/Signers.cs', 'return book.Text != "";', 'return true;')]),
 ('KEY-5', 'restoreForgetsTheCityKey', ['Restore.WholeStory'], [(D+'Communities/Communities.cs', 'coalesce(@Open, open_key)', 'open_key')]),
 ('COMM-7', 'skipsAHole', ['Pass.NothingMissing'], [('src/Contract/CityGate.cs', 'if (o.After > read) return Refusals.OrdersMissing;', '')]),
 ('PASS-4', 'noCityKey', ['Pass.FalseCity'], [('src/Contract/Pass.cs', ' + "\\n" + cityKey)', ')')]),
 ('SHELL-4', 'answersFromAnyCopy', ['RestoreOld.OldCopyUnder'], [('src/Shell/Web.cs', 'await h.Of<Gate>().Same(t); ', '')]),
 ('SHELL-6', 'silentAboutDamage', ['Journal.Torn'], [('src/Shell/Opening.cs', 'if (bad.New > 0 && !journalIsLost)', 'if (bad.New < 0 && !journalIsLost)')]),
 ('DEL-1', 'forgetsTheNewNumber', ['RestoreOld.WhatTheCopy'], [(D+'Deletion/Forgetting.cs', 'await Tell(t, e.Known, NewsKinds.Gone, e.Deletion);', 'await passes.Tell(t, e.Account, NewsKinds.Gone, null);')]),
 ('SHELL-4', 'trustsEmptyFile', ['RestoreJournal.'], [('src/Shell/Journal.cs', 'var wrong = file.Gone ?', 'if (file.Gone) file.Create(); var wrong = file.Gone ?')]),
 ('SHELL-5', 'forgetsToReplay', ['Restore.WholeStory'], [('src/Shell/Opening.cs', 'await own.Again(t, a); n++;', 'n++;')]),
 ('SHELL-5', 'sameLife', ['Restore.WholeStory'], [('src/Shell/Opening.cs', 'Math.Max(last, here) + 1;', 'Math.Max(last, here);')]),
 ('SHELL-5', 'lifeFromCopy', ['Restore.WholeStory'], [('src/Shell/Opening.cs', 'Math.Max(last, here) + 1', 'Math.Max(0, here) + 1')]),
 ('SHELL-6', 'noChecksum', ['Journal.Torn'], [('src/Shell/Journal.cs', "s[16] != ' ' || s[..16] != Sum(s[17..])", "s[16] != ' '")]),
 ('SHELL-9', 'journalCanBeChanged', ['Shape.ProgramCannot'], [('db/003-rights.sql', 'grant select, insert, update (written) on shell.journal', 'grant select, insert, update on shell.journal')]),
 ('SHELL-11', 'loginInTrace', ['Trace.'], [(D+'Door/Sessions.cs', 'who = await Enter(tx,', 'System.Diagnostics.Activity.Current?.SetTag("who", login); who = await Enter(tx,')]),
 ('SHELL-12', 'nakedNo', ['Crash.DatabaseAway', 'Crash.DatabaseHangs'], [('src/Shell/Web.cs', 'catch (Exception e) when (Away(e))', 'catch (Exception e) when (Away(e) && false)')]),
 ('SHELL-13', 'noBeat', ['RestoreQuiet.'], [('src/Shell/Journal.cs', 'if (lives > row.Life || beat > row.Beat)', 'if (lives > row.Life)'), ('src/Shell/Journal.cs', 'if (row.Beat > beat + 1 || row.Life > lives)', 'if (row.Life > lives)')]),
 ('SHELL-14', 'wrongOrder', ['Restore.WholeStory'], [('src/Shell/Opening.cs', '.OrderBy(a => a.No))', '.OrderByDescending(a => a.No))')]),
 ('DOOR-1', 'twoSteps', ['Door.TwoHundred'], [('db/001-login-tables.sql', 'PRIMARY KEY ("LoginProvider", "ProviderKey")', 'PRIMARY KEY ("LoginProvider", "ProviderKey", "UserId")'), (D+'Door/Sessions.cs', 'await accounts.Login(t, hash); ', ''), (D+'Door/Sessions.cs', 'await accounts.Now(t, hash, id);', '')]),
 ('BAN-1', 'accountAfterLogin', ['Bans.BansOnOld'], [(D+'Door/Accounts.cs', 'is { } now) await Take(t, now);', 'is { } now) _ = now;'), ('src/Shell/Work.cs', 'when (turn < 4 &&', 'when (turn < 1 &&')]),
 ('SHELL-4', 'forgetsWhichDatabase', ['RestoreOld.OldCopyBetween'], [('src/Shell/Journal.cs', 'written >= @written and " + Here + " = @home)",', 'written >= @written and @home <> \'\')",')]),
 ('SHELL-6', 'startsOverDamage', ['Journal.Torn'], [('src/Shell/Journal.cs', '!compared && file.Damaged(damage).New > 0 ?', '!compared && file.Damaged(damage).New < 0 ?')]),
 ('SHELL-4', 'remembersTheOldFile', ['Large.Damage'], [('src/Shell/Journal.cs', 'itsLife, false, [], new(), 0, -1, 0);', 'itsLife, false, inFile, damage, read, beat, lives);')]),
 ('SHELL-4', 'forgetsHowLong', ['Large.BothPutBack', 'Large.BothPutBackBetween'], [('src/Shell/Journal.cs', ': beat < beatBefore || !before.IsSubsetOf(inFile) ?', ': beatBefore < -1 ?')]),
 ('SHELL-6', 'countsWhatWasSeen', ['Large.OpenedBehind'], [('src/Shell/Journal.cs', 'bad.Count(b => !seen.Contains(JournalFile.Sum(b)))', 'bad.Count - seen.Count')]),
 ('SHELL-2', 'saysYesForOthers', ['Large.OneWrites'], [('src/Shell/Journal.cs', 'if (done <= came)', 'if (done < came || !good)')]),
 ('SHELL-6', 'losesTheLastLine', ['Large.OpenedBehind'], [('src/Shell/Opening.cs', '{ See(whole, tail); tail = ""; }', '{ tail = ""; }')]),
 ('SHELL-6', 'silentAboutATornLine', ['Large.OpenedBehind'], [('src/Shell/Opening.cs', 'if (tail != "")', 'if (tail == "x")')]),
 ('SHELL-5', 'takesTheBeginning', ['Large.Reading'], [('src/Shell/Opening.cs', 'if (end < 0) return', 'if (end < -1) return')]),
 ('DOOR-2', 'ticketTwice', ['Door.TicketUsed', 'Replay1.DoorWalks'], [(D+'Door/Sessions.cs', 'until }) == 0)', 'until }) == -1)')]),
 ('DOOR-5', 'graceForBoth', ['Door.ThiefWithinGrace', 'Door.RefreshAtOnce'], [(D+'Door/Sessions.cs', 'if (!ReferenceEquals(other, mine) && !await tokens.HasStatusAsync(other, Statuses.Revoked)) await tokens.TryRevokeAsync(other);', '_ = other;')]),
 ('DOOR-5', 'keepsChain', ['Door.ThiefWithinGrace'], [(D+'Door/Sessions.cs', 'await all.TryRevokeAsync(a);', '')]),
 ('DOOR-5', 'noQueueForOneSession', ['Door.RefreshAtOnce'], [(D+'Door/Sessions.cs', '''where "Id" = {session} for update""");''', '''where "Id" = {session}""");''')]),
 ('DOOR-6', 'onlyAtLogin', ['Bans.EveryUse', 'Model1.'], [(D+'Door/Accounts.cs', 'if (r != null && r.ShutUntil > t.Now) throw', 'if (r != null && r.ShutUntil > t.Now && false) throw')]),
 ('DOOR-7', 'noStamp', ['Bans.LoginDuringBan', 'Replay1.DoorWalks'], [(D+'Door/Accounts.cs', 'r.Stamp != who.Stamp ||', '')]),
 ('DOOR-9', 'forgetsTheHash', ['Bans.DeleteDoesNotHelp', 'Bans.DeleteFirst'], [(D+'Door/Accounts.cs', '        foreach (var hash in hashes)\n        {\n            if (await Login', '        foreach (var hash in hashes.Take(0))\n        {\n            if (await Login')]),
 ('DOOR-11', 'keepsSessions', ['Restore.WholeStory'], [(D+'Front/Restore.cs', 'await accounts.EndEverybody(t); ', '')]),
 ('COMM-1', 'countsWithoutLock', ['Communities.AtMostThreeAlso'], [(D+'Front/Requests.cs', 'Register(t, me, a); }, alone: true, journal: true, often: false);', 'Register(t, me, a); }, journal: true, often: false);')]),
 ('COMM-5', 'believesTheCaller', ['Communities.AddressIsTheirs'], [(D+'Program.cs', 'if (set.BehindProxy) s.Conf', 's.Conf'), (D+'Program.cs', 'if (set.BehindProxy) app.', 'app.')]),
 ('COMM-7', 'numberNotHeld', ['News.'], [('db/002-ours.sql', 'create table pass.card (', 'create sequence communities.n; grant usage on communities.n to door;\ncreate table pass.card ('),
    (D+'Communities/Communities.cs', 'update communities.community set news = news + 1 where id = @community returning news', "select nextval('communities.n') where @community is not null")]),
 ('COMM-10', 'newsBeforeJournal', ['Journal.AwaySaysSo'], [(D+'Communities/Communities.cs', 'and not j.written)', 'and false)')]),
 ('PASS-2', 'anyServer', ['Pass.TwoCommunities', 'Replay1.PassWalks'], [('src/Contract/CityGate.cs', 'if (body.Community != m.Community) return Refusals.PassOtherServer;', '')]),
 ('PASS-3', 'signatureNotLookedAt', ['Pass.Oracle'], [('src/Contract/Pass.cs', 'if (!key.VerifyData(', 'if (key.KeySize == 0 && !key.VerifyData(')]),
 ('PASS-4', 'noProof', ['Pass.CopiedPass', 'Replay1.PassWalks'], [('src/Contract/CityGate.cs', '|| !player.VerifyData(', '|| player.KeySize == 0 && !player.VerifyData(')]),
 ('PASS-6', 'noLock', ['Bans.PassDuringBan'], [(D+'Door/Accounts.cs', '''for {(alone ? "update" : "share")} of a''', '''{(alone ? "for update of a" : "")}''')]),
 ('PASS-8', 'believesClock', ['Pass.ClockBack', 'Replay1.PassWalks'], [('src/Contract/CityGate.cs', 'if (now < least) now = least;', '')]),
 ('PASS-10', 'oldLife', ['Restore.WholeStory'], [('src/Contract/CityGate.cs', 'if (body.Life < m.Life) return Refusals.PassRenew;', '')]),
 ('BAN-3', 'staffFromOutside', ['Rights.'], [('src/Shell/Web.cs', "if (h.Connection.LocalPort != port) throw new Refuse(Refusals.BadRequest, 404);", '')]),
 ('DEL-1', 'keepsTheTokens', ['Deletion.Everywhere'], [(D+'Door/Accounts.cs', '''        await t.Do("""delete from door."OpenIddictTokens" where "Subject" = @s""", new { s = account.ToString() });\n        await t.Do("""delete from door."OpenIddictAuthorizations" where "Subject" = @s""", new { s = account.ToString() });''', '')]),
 ('-', 'nothingTill', ['TillBuy.', 'TillSpend.', 'TillBack.', 'TillTrouble.', 'TillRestore.', 'Keeper.'], []),
 ('-', 'nothingTrips', ['Trips.', 'TripsAlone.'], []),
 ('TILL-1', 'creditsTwice', ['TillBuy.CoinsOnce'], [(T+'Hearing.cs', 'if (o.State is "paid" or "back") return; ', 'if (o.State is "back") return; if (o.State == "paid") { await t.Do("update till.lot set size = size + @Coins, free = free + @Coins where id = @Id", o); return; }')]),
 ('TILL-2', 'shopHearsFirst', ['TillRestore.JournalAway'], [(T+'Program.cs', 'var o = await Safely(h, t => h.Of<Books>().Buy(', 'var o = await Act(h, t => h.Of<Books>().Buy(')]),
 ('TILL-3', 'believesTheAnswer', ['TillBuy.NothingWithoutHisYes'], [(T+'Program.cs', 'try { await shop.Charge(id); }', 'try { await shop.Charge(id); await h.Of<Counter>().Hear(new(a.Order, "charged", 499, 0, default)); }')]),
 ('TILL-4', 'believesAnySum', ['TillBuy.ShopSays'], [(T+'Hearing.cs', '(said.Cents, said.BackCents) != (o.Cents, 0)', 'said.BackCents != 0')]),
 ('TILL-4', 'noReport', ['TillBack.BankTakes'], [(T+'Program.cs', 'foreach (var o in got) { await HearOne(o);', 'foreach (var o in got) {')]),
 ('TILL-5', 'othersLose', ['TillBack.Undoes'], [(T+'Hearing.cs', 'and l.id <> @id and not l.gone"', 'and l.id <> @id and false"')]),
 ('TILL-5', 'keepsTheThing', ['TillBack.Undoes', 'TillBack.BankTakes'], [(T+'Hearing.cs', 'set ended = @at where id = any(@hit)"', 'set ended = @at where id = any(@hit) and false"')]),
 ('TILL-6', 'purseNotHeld', ['TillSpend.TwoHundred', 'TillSpend.SameRequest'], [(T+'Books.cs', 'from till.purse where account = @account for update"', 'from till.purse where account = @account"')]),
 ('TILL-7', 'spendsFrozen', ['TillTrouble.WishWaits'], [(T+'Books.cs', 'and hold is null and free > 0 order', 'and free > 0 order')]),
 ('TILL-7', 'silenceIsNo', ['TillTrouble.WishWaits'], [(T+'Program.cs', 'var taken = await shop.PayBack(id); var said = await shop.Ask(id);', 'bool taken; try { taken = await shop.PayBack(id); } catch (ShopAway) { await In(async t => { await books.Deny(t, id, wish); return 0; }); return; } var said = await shop.Ask(id);')]),
 ('TILL-8', 'orderNotLogged', ['TillRestore.FromThe'], [(T+'Books.cs', 'await t.Journal("asked", e); ', '')]),
 ('TILL-8', 'spendNotLogged', ['TillRestore.FromThe'], [(T+'Books.cs', 'await t.Journal("spent", e); ', '')]),
 ('TILL-8', 'wishNotLogged', ['TillRestore.FromThe'], [(T+'Hearing.cs', 'o.PartCents, by); await t.Journal("hold", e, request); ', 'o.PartCents, by); ')]),
 ('TILL-8', 'backNotLogged', ['TillRestore.FromThe'], [(T+'Hearing.cs', 'await t.Journal("back", e); ', '')]),
 ('TILL-9', 'alwaysOpen', ['TillTrouble.SalesNeed'], [(T+'Program.cs', 'until = case when @wrong::text is null and', 'until = case when')]),
 ('TILL-9', 'neverEnds', ['TillTrouble.SalesNeed'], [(T+'Reading.cs', 'coalesce(until > @Now, false) from', 'until is not null from')]),
 ('TILL-10', 'noStop', ['TillTrouble.Flood'], [(T+'Hearing.cs', '>= @MostBacks) from', '>= @MostBacks + 1000) from')]),
 ('TILL-10', 'partIsNothing', ['TillBack.PartGoes'], [(T+'Hearing.cs', 'if (said.BackCents > o.PartCents &&', 'if (said.BackCents < 0 &&')]),
 ('TILL-11', 'noLimit', ['TillBuy.PurseHas'], [(T+'Books.cs', 'if (await Has(t, account) + p.Coins > set.MostCoins)', 'if (p.Coins < 0)')]),
 ('TILL-10', 'floodForgets', ['TillTrouble.Flood'], [(T+'Hearing.cs', 'waits = lot.HoldWhy == "many-backs"', 'waits = false')]),
 ('TILL-7', 'lateReleaseCounts', ['TillBack.PartGoes'], [(T+'Books.cs', 'if (await t.Did(request, "free", "order", id.ToString())) return; ', ''), (T+'Books.cs', 'await t.Journal("free", e, request);', 'await t.Journal("free", e);')]),
 ('TILL-9', 'shutIsForgotten', ['TillRestore.ShutStays'], [(T+'Books.cs', 'await t.Journal("sales", e, request); ', '')]),
 ('TILL-11', 'chargesOldOrders', ['TillTrouble.OldOrder'], [(T+'Program.cs', 'if (state != "failed" && salesOpen && young) try', 'if (salesOpen) try')]),
 ('TILL-7', 'paysAfterTheBank', ['TillTrouble.BankWas'], [(T+'Program.cs', ' || now.State == "back") return;', ') return;')]),
 ('TILL-7', 'paysAnySum', ['TillTrouble.WrongSum'], [(T+'Program.cs', 'if (!await Hear(now) || now', 'await Hear(now); if (now')]),
 ('TILL-9', 'openBeforeItHeard', ['TillRestore.FromThe'], [(T+'Program.cs', 'is null and heard is not null and why', 'is null and why')]),
 ('TILL-10', 'releasesWhatHeSaw', ['TillBack.PartGoes'], [(T+'Program.cs', 'first: async (h, a) => { try { await h.Of<Counter>().BeforeRelease(Order(a.Order), Id(a.Request)); } catch (ShopAway) { throw Away; } }, ', '')]),
 ('TILL-10', 'anyWordFrees', ['TillBack.WordThat'], [(T+'Program.cs', '!await Look(id)) throw', '!await Look(id) && id < 0) throw')]),
 ('TILL-7', 'lateNoEndsNewer', ['TillTrouble.LateNo'], [(T+'Hearing.cs', " or @By::text is not null)", ")")]),
 ('TILL-7', 'deniesAfterAnyWord', ['TillTrouble.NoWithAWrong'], [(T+'Program.cs', 'if (fits && !taken', 'if (!taken')]),
 ('TILL-4', 'oddWordFreezesNot', ['TillBack.DoubtStays'], [(T+'Hearing.cs', 'where id = @id and hold is null and not gone', 'where id = @id and false')]),
 ('TILL-4', 'noForgetsTheDoubt', ['TillBack.DoubtStays'], [(T+'Hearing.cs', 'if (o.PartCents > 0 || (await Doubts(t, id)).Count > 0)', 'if (o.PartCents > 0)')]),
 ('TILL-4', 'doubtNeedsALot', ['TillBack.DoubtStays'], [(T+'Hearing.cs', '@at, case when " + Unjudged + " then', '@at, case when false and " + Unjudged + " then')]),
 ('TILL-4', 'judgesUnseen', ['TillBack.DoubtStays'], [(T+'Books.cs', '|| !open.ToHashSet().SetEquals(doubts))', ')')]),
 ('TILL-8', 'doubtNotLogged', ['TillRestore.DoubtComes'], [(T+'Hearing.cs', 'await t.Journal("doubt", e); ', '')]),
 ('TILL-4', 'judgedComesAgain', ['TillBack.DoubtStays'], [(T+'Hearing.cs', 'where order_id = @Id and word = @Word)', 'where order_id = @Id and word = @Word and not judged)')]),
 ('TILL-10', 'amountNotSeen', ['TillBack.PartGoes'], [(T+'Books.cs', 'if (o.PartCents != back ||', 'if (back < 0 ||')]),
 ('TILL-7', 'partEndsTheWish', ['TillTrouble.PartDoesNot'], [(T+'Hearing.cs', 'var stays = l.Hold == "wish" || ', 'var stays = ')]),
 ('TILL-10', 'partHidesTheFlood', ['TillTrouble.Flood'], [(T+'Hearing.cs', '|| l.HoldWhy == "many-backs";\n', ';\n')]),
 # ---- trips
 ('TRIP-1', 'namesTheOldNumber', ['Trips.Permission', 'Trips.Storm'], [(V+'Stays.cs', 'if (p == null || p.Number != g.Mover.Number) drop', 'if (p == null) drop')]),
 ('TRIP-1', 'homeWhileUsed', ['Trips.PlacesGivenBack'], [(V+'Trips.cs', ' and not p.named and (p.home', ' and (p.home')]),
 ('TRIP-1', 'overTooSoon', ['Trips.DeadCity', 'Trips.Storm'], [(V+'Rows.cs', "interval '2 hours'", "interval '50 minutes'")]),
 ('TRIP-1', 'leavesFromAfar', ['Trips.FourFriends', 'Trips.Storm'], [(V+'Trips.cs', 'known.Any(k => rows[k.Account].At != me) ? TripWhy.NotHere\n            : known.Any(k => rows[k.Account].Number + 1', 'false ? TripWhy.NotHere\n            : known.Any(k => rows[k.Account].Number + 1')]),
 ('TRIP-2', 'decidesAgain', ['Trips.SameAnswer', 'Trips.Storm'], [(V+'Trips.cs', 'if (c.State != "open") return await Say(t, me, c);', '')]),
 ('TRIP-2', 'noKeepsTheNumber', ['Trips.SameAnswer', 'Trips.Storm'], [(V+'Rows.cs', 'if (!e.Yes) await t.Do(', 'if (!e.Yes) { } else if (t.Now.Year < 2000) await t.Do(')]),
 ('TRIP-2', 'anyNumberLeaves', ['Trips.SameAnswer'], [(V+'Trips.cs', ': known.Any(k => rows[k.Account].Number + 1 != k.Number) ? TripWhy.OldHandOver\n            : await', ': false ? TripWhy.OldHandOver\n            : await')]),
 ('TRIP-3', 'yesWithoutRoom', ['Trips.SameAnswer', 'Trips.FourFriends'], [(V+'Trips.cs', 'return await Say(t, me, no == null ? c : await Decide(t, c, no, turned: turned.Length > 0 ? turned : null));', 'return await Say(t, me, await Decide(t, c, no));')]),
 ('TRIP-3', 'waitsForEver', ['Trips.SilentTarget'], [(V+'Stays.cs', "where state = 'open' and asked < @old", "where state = 'open' and asked < @old and size < 0"), (V+'Trips.cs', 'c.Asked + Silence < t.Now ? TripWhy.NoAnswer', 'false ? TripWhy.NoAnswer')]),
 ('TRIP-4', 'placesGoneNobodyHome', ['Trips.PlacesGivenBack'], [(V+'Trips.cs', 'if (stand.Length > 0) await SendHome(t, stand, "places-given-back");', '')]),
 ('TRIP-5', 'namesWhoCalled', ['Trips.CallsHome'], [(V+'Stays.cs', 'else if (p.Recalled) letGo.Add(g.Mover); else', 'else')]),
 ('TRIP-5', 'oldWishEndsNewStay', ['Trips.CallsHome'], [(V+'Stays.cs', ' and p.number = @Number for update', ' for update'), (V+'Rows.cs', 'account = @Account and number = @Number and at <> home', 'account = @Account and at <> home')]),
 ('TRIP-5', 'oneHoldsUpAll', ['Trips.FriendsGoHomeEachByHimself'], [(V+'Trips.cs', 'var go = stand.Where(', 'var go = stand.Length < known.Length ? [] : stand.Where('), (V+'Trips.cs', 'if (go.Length == 0 && stand.Length > 0) throw', 'if (go.Length == 0 && stand.Length == known.Length) throw')]),
 ('TRIP-5', 'takesThePassedOver', ['Trips.FriendsGoHomeEachByHimself'], [(V+'Rows.cs', 'if (e.Over?.Contains(p) == true) continue;', '')]),
 ('TRIP-5', 'heldGoesToo', ['Trips.OneFriendIsHeld'], [(V+'Trips.cs', 'stand.Where(a => until == null || !rows[a].Named)', 'stand.Where(a => until == null || !rows[a].Named || stand.Length > 1)')]),
 ('TRIP-5', 'forgetsThePassedOver', ['TripsAlone.PassedOver'], [(V+'Trips.cs', 'over == null ? null : named[true].ToArray()', 'null')]),
 ('TRIP-7', 'anyClock', ['Trips.ClockDiffers'], [(V+'Stays.cs', 'theirs >= ours * 3.0 / 4 && theirs <= ours * 4.0 / 3 ?', 'theirs > double.MinValue ?')]),
 ('TRIP-8', 'staysForEver', ['Trips.DeadCity'], [(V+'Stays.cs', 'if (await Batch(t, "true", new { t.Now })) return false;', '')]),
 ('TRIP-9', 'newLifeAtOnce', ['Trips.CityPutBack', 'Trips.Storm'], [(V+'Stays.cs', 'var why = until != null ? TripWhy.OlderLifeRuns :', 'var why =')]),
 ('TRIP-9', 'oldLifeSpeaks', ['Trips.CityPutBack', 'Trips.Storm'], [(V+'Trips.cs', 'if (now != said) throw', 'if (now == null) throw')]),
 ('TRIP-9', 'newLifeSendsHome', ['Trips.CityPutBack', 'Trips.Storm'], [(V+'Trips.cs', 'until == null || !rows[a].Named', 'until?.Year != 2000 || !rows[a].Named')]),
 ('TRIP-9', 'askTwiceTwoLives', ['Trips.CityPutBack'], [(V+'Stays.cs', 'if (life != now)', 'if (life != Guid.Empty)')]),
 ('TRIP-10', 'tripsNotInJournal', ['TripsAlone.StormWithRestore'], [('src/Door/Front/Restore.cs', 'await trips.Again(t, a, k => a.Body.Deserialize(k, JournalFile.Form)!);', '')]),
 ('TRIP-10', 'forgetsWhenItNamed', ['TripsAlone.StormWithRestore', 'TripsAlone.WeWere'], [(V+'Rows.cs', 'if (doubt) await AllNow(t);', ''), (V+'Rows.cs', '        await AllNow(t);\n', '')]),
 ('TRIP-10', 'jumpUnseen', ['TripsAlone.WeWere'], [('src/Door/Front/TripRequests.cs', '.TotalSeconds) > 5)', '.TotalSeconds) > 5e9)')]),
 ('TRIP-10', 'opensByItself', ['TripsAlone.JournalLost'], [(V+'Rows.cs', 'await t.Do("update travel.centre set shut = @Now", new { t.Now });', '')]),
 ('TRIP-11', 'answerOnlyOnce', ['Trips.FourFriends', 'Trips.Storm'], [(V+'Rows.cs', "home_done = kind = 'return'", 'home_done = true')]),
 ('TRIP-7', 'oldStampsCount', ['Trips.LateLetters'], [(V+'Stays.cs', ' || p[0] != era.ToString("N")', '')]),
 ('TRIP-8', 'onlyTheFirst500', ['Trips.FiveHundred'], [(V+'Trips.cs', '{ while (await Batch(t, which, with)) { } }', '{ await Batch(t, which, with); }')]),
 ('TRIP-8', 'calledHomeWaits', ['Trips.CalledHome'], [(V+'Stays.cs', ' and not p.recalled and w.older', ' and w.older')]),
 ('BAN-1', 'forgottenHearNothing', ['TripsAlone.OnlyTheJournal'], [(D+'Door/Accounts.cs', 'if (who == null) { foreach (var one in await Forgotten(t, hash)) hit.Add((one, await Settle(t, hash, one))); continue; }', 'if (who == null) continue;')]),
 ('TRIP-10', 'jumpOpens', ['TripsAlone.JournalLost'], [(V+'Rows.cs', ', shut = case when shut is not null then @Now end', '')]),
 ('TRIP-10', 'forgetsTheLoss', ['TripsAlone.JournalLost'], [('src/Shell/Opening.cs', 'journalIsLost || missed', 'journalIsLost')]),
 ('TRIP-10', 'opensAtOnce', ['TripsAlone.JournalLost'], [(V+'Stays.cs', 'since + Stay > t.Now)', 'since > t.Now)')]),
 ('TRIP-11', 'oldCallsFirst', ['Trips.OldCalls'], [(V+'Trips.cs', "(state = 'open' or state = 'yes' and exists (select from travel.person p where p.at = @me and p.home = by and p.call = id))", "state <> 'no'")]),
 ('TRIP-2', 'throwsWithoutLogin', ['TripsAlone.OnlyTheJournal'], [(V+'Trips.cs', 'await accounts.Lasts(t, a);', 'await accounts.Buyer(t, a);')]),
 ('BAN-1', 'onlyCardsHear', ['TripsAlone.OnlyTheJournal'], [(D+'Pass/Passes.cs', 'select community, person from {Cards} c where account', 'select community, person from pass.card c where account')]),
 ('COMM-1', 'otherOwnerToo', ['Trips.WhoMayNot'], [(V+'Trips.cs', ': !await places.SameOwner(t, me, to) ? TripWhy.OtherOwner', '')]),
 ('DEL-1', 'tripsKeepHim', ['Trips.WhoMayNot'], [('src/Door/Deletion/Forgetting.cs', 'await trips.Forget(t, e.Account); ', '')]),
 ('DEL-6', 'deletesBesideAnOrder', ['TillDoor.CoinsDoNot'], [('src/Door/Front/Requests.cs', 'if (await h.Of<Accounts>().Buying(t, me.Account, then))', 'if (false)')]),
 ('DEL-6', 'oldCardForgetsBuyer', ['TillDoorAlone.Paying'], [('src/Door/Front/Requests.cs', 'await h.Of<Accounts>().Bought(t, me.Account) ? throw new Refuse(Refusals.SessionOver, 401) : (null, none)', '(null, none)')]),
 ('TILL-9', 'chargesWhileShut', ['TillTrouble.ShutTakes'], [(T+'Program.cs', 'if (state != "failed" && salesOpen && young) try', 'if (state != "failed" && young) try')]),
 ('TILL-4', 'believesNextYear', ['TillTrouble.BrokenLine'], [(T+'Program.cs', 'greatest(report_to, least(@seen, @Now))', 'greatest(report_to, @seen)')]),
 ('TILL-4', 'oneLineStopsAll', ['TillTrouble.BrokenLine'], [(T+'Program.cs', '{ await HearOne(o);', '{ await Hear(o);')]),
 ('TILL-13', 'anybodyIsTheDoor', ['TillSpend.OnlyDoor'], [(T+'Program.cs', 'Inside(h, h.Of<TillSettings>().Port, "Door", h.Of<TillKeys>().Door);', '')]),
 ('TILL-13', 'anybodysOrder', ['TillSpend.NobodyElses'], [(T+'Hearing.cs', '|| account is { } a && a != o.Account)', ')')]),
 ('SHELL-15', 'awayIsGone', ['Keeper.AwayIsNotLost'], [('src/Shell/Place.cs', 'get { var a = Send(HttpMethod.Get, "length");', 'get { (HttpStatusCode Status, byte[] Body) a; try { a = Send(HttpMethod.Get, "length"); } catch (IOException) { return false; }')]),
 ('SHELL-15', 'takesAnything', ['Keeper.OnlyGrows'], [('src/Keeper/Program.cs', "text.EndsWith('\\n') && text[..^1].Split('\\n').All(JournalFile.Whole) ? all : null", 'text != "" ? all : null')]),
 ('SHELL-15', 'oneKeyForAll', ['Keeper.OnlyGrows'], [('src/Shell/Place.cs', 'HMACSHA256.HashData(keepers, System.Text.Encoding.UTF8.GetBytes(journal))', 'keepers')]),
 ('SHELL-15', 'diskAwayIsGone', ['Keeper.OnlyGrows'], [('src/Keeper/Program.cs', "|| !make && !Directory.Exists(folder)) return", ") return")]),
 ('SHELL-15', 'onePieceOnly', ['Keeper.OnlyGrows'], [('src/Shell/Place.cs', 'if (a.Body.Length < want || all.Length >= most) return', 'return')]),
 ('DEL-6', 'orderIsNothing', ['TillDoor.CoinsDo'], [('src/Door/Front/Purse.cs', ' || p.Orders.Any(o => o.State == "asked")', '')]),
]

def one(f):
    line, name, tests, edits = f; to = os.path.join(BASE, name); t0 = time.time()
    for old in glob.glob(to + '*'): shutil.rmtree(old, ignore_errors=True) if re.fullmatch(re.escape(to.replace(chr(92), '/')) + r'(-\d{6})?', old.replace(chr(92), '/')) else None
    if os.path.exists(to): to += time.strftime('-%H%M%S')                 # something still holds the old one: never build on leftovers
    shutil.copytree(SRC, to, ignore=lambda d, n: [x for x in n if x in ('run', '.git', 'models', 'faults')])
    os.makedirs(to + '/run/pg'); [shutil.copy(p, to + '/run/pg/') for p in glob.glob(SRC + '/run/pg/*.txt') if 'log' not in p]
    for file, old, new in edits:
        p = os.path.join(to, file); s = open(p, encoding='utf-8', newline='').read().replace('\r\n', '\n')
        if s.count(old) != 1: return line, name, 'BROKEN', f'{s.count(old)} places for: {old[:60]}', 0
        open(p, 'w', encoding='utf-8', newline='').write(s.replace(old, new))
    b = subprocess.run([DOTNET, 'build', to + '/Online.slnx', '-c', 'Release', '-v', 'q', '--nologo', '-tl:off', '-clp:ErrorsOnly;NoSummary', '-m:2', '-p:TreatWarningsAsErrors=false', '-nodeReuse:false', '-p:UseSharedCompilation=false'], capture_output=True, text=True, encoding='utf-8', errors='replace')
    if b.returncode: return line, name, 'BROKEN', b.stdout[-300:], 0
    said = []
    for t in tests:
        r = subprocess.run([DOTNET, 'exec', to + '/tests/bin/Release/net10.0/Online.Tests.dll', '-maxthreads', '2', '-method', f'*.{t}*'], capture_output=True, text=True, encoding='utf-8', errors='replace', cwd=to)
        failed = [l.strip() for l in r.stdout.splitlines() if '[FAIL]' in l]
        if failed: why = re.search(r'\[FAIL\]\s*\n\s*(.*)', r.stdout); why = why.group(1)[:110] if why else ''
        said.append(f"{t.rstrip('.')} " + (f'noticed ({why})' if failed else 'DID NOT NOTICE' if 'Total: ' in r.stdout and 'Total: 0' not in r.stdout else 'DID NOT RUN'))
    shutil.rmtree(to, ignore_errors=True)
    return line, name, 'caught' if any(' noticed (' in x for x in said) else 'NOT CAUGHT', ', '.join(said), time.time() - t0

SRC = os.path.abspath(sys.argv[1]); BASE = os.path.join(os.path.dirname(SRC), 'faults-work'); os.makedirs(BASE, exist_ok=True)
DOTNET = next(p for p in (os.environ.get('DOTNET', 'dotnet'), 'dotnet') if p == 'dotnet' or os.path.exists(p))
want = [f for f in FAULTS if len(sys.argv) < 3 or sys.argv[2] in f[0] + ' ' + f[1]]
if not want: sys.exit('no fault has such a name')
if len(sys.argv) > 4: part, of = map(int, sys.argv[4].split('/')); assert 0 <= part < of; want = want[part::of]          # 0/2 and 1/2 = half on each of two machines
if len(sys.argv) > 3 and sys.argv[3] == 'places':          # only: does each fault still find its place? A second long, so it is asked before every commit
    lost = [f'{f[1]}: {p}' for f in want for p, old, _ in f[3] if open(p if os.path.isabs(p) else os.path.join(SRC, p), encoding='utf-8', newline='').read().replace('\r\n', '\n').count(old) != 1]
    print('\n'.join(lost) or f'{len(want)} faults find their place'); sys.exit(bool(lost))
# one PostgreSQL for all copies: this test starts it if it is not up, and none of them starts one of its own
up = subprocess.run([DOTNET, 'exec', SRC + '/tests/bin/Release/net10.0/Online.Tests.dll', '-method', '*.Door.OnlyHashes*'], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, cwd=SRC)
if up.returncode: sys.exit('the sources without a fault do not even pass Door.OnlyHashes')
if 'ONLINE_PG' not in os.environ:
    word = open(SRC + '/run/pg/postgres.txt', encoding='utf-8').read().strip()
    os.environ['ONLINE_PG'] = f'Host=127.0.0.1;Port=5480;Username=postgres;Password={word};Database=postgres;Timeout=15;Include Error Detail=true'
bad = 0
with ThreadPoolExecutor(int(sys.argv[3]) if len(sys.argv) > 3 else 3) as x:
    for r in (d.result() for d in as_completed([x.submit(one, f) for f in want])):
        bad += r[2] != ('NOT CAUGHT' if r[1].startswith('nothing') else 'caught'); print(f'{r[0]:<9} {r[1]:<22} {r[2]:<10} {r[4]:4.0f} s  {r[3]}', flush=True)
print(f'{len(want)} runs (nothing... = no fault planted), {len(want) - bad} as they should be'); sys.exit(bad != 0)
