# Promises

Words: *account* = one person at us. *Community* = one owner's server. *Person number* = what one community calls one account. *Pass* = signed paper a player shows a server. *Shut* = the backend answers only "come back later".

## 3. Module by module

"Paper" = the model holds and its planted fault is caught. "Test" = a test against the running program, by its name in `tests/`; a name that does not exist fails the build (`Shape.SpecNamesRealTests`).

### SHELL: nothing we said yes to is forgotten
Class dangerous. **Not here:** backups themselves (hosting).

| Line | What must be true | Paper | Test |
|---|---|---|---|
| SHELL-1 | Yes is said after the commit, never before. What was answered survives a kill at any moment | `door.qnt` | `Kill1.*` to `Kill4.*` (25 kills each) |
| SHELL-2 | Ban, end of a ban, deletion, closed community and changed server key are written to the **journal** too: a file at another place that only grows. The row for it is part of the transaction, the file follows. The asker hears "done" only when the file has it; until then `journal-away`: the act counts, but a restore could still forget it | `restore.qnt`, fault `yesBeforeJournal` | `Journal.*` |
| SHELL-3 | The journal holds only our numbers and keyed hashes, never a name or a store number of a person. The name of a community is in it: it stands in the public list anyway | | `Journal.NoStoreNumber` |
| SHELL-4 | The program opens only when database and journal fit: no journal line the database does not know, no written row that is gone from the file, no beat in the file that is newer than the database's. It looks at the start and every second, and every request asks in its own transaction whether this is still the database that was looked at (its number, and when its PostgreSQL started). A journal with a line nobody can read is `journal-damaged`: shut until a person opens. A folder that is away for a moment is no lost journal. The two are first made by hand, once (`vo start` does it for the test place): no file = **shut** | `restore.qnt`, faults `opensAnyway`, `trustsEmptyFile` | `Restore.WholeStory`, `RestoreQuiet.ActsThatCommittedInTheOtherOrder`, `RestoreJournal.*`, `RestoreOld.OldCopyUnderARunningRequest`, `RestoreOld.JournalFolderAwayForAMoment` |
| SHELL-5 | Opening after a restore, in this order: write "life k" to the journal, k one higher than any there; then in one transaction take k, replay the journal, end all sessions; then open. Twice, or the same copy again, does no harm. If the journal itself is short or damaged, a person must say so by name; then k comes from the clock, because nobody knows how many lives there were. Pass keys made since the copy are found again in the key folder | `restore.qnt`, faults `forgetsToReplay`, `sameLife`, `lifeFromCopy`, `keepsSessions` | `Restore.*`, `RestoreOld.*` |
| SHELL-13 | Once a minute both sides are counted on by one (the beat), and both count the acts written, so an old copy is seen even when nobody was banned since. **Limit:** a copy younger than a minute, without any act of SHELL-2 since, passes for the real one: a logout of that minute is undone. While the journal cannot be written the beat stands still, and that minute lasts as long | `restore.qnt`, fault `noBeat` | `RestoreQuiet.QuietDay` |
| SHELL-14 | A journal row gets its number while the account (or community) is held. Replay goes by number, never by place in the file. The last word about a person is the last word after a restore | `restore.qnt` LastWordCounts, fault `fileOrder` | `Restore.WholeStory` |
| SHELL-15 | The journals can lie with the keeper, a small program on another machine. It can make a journal, add whole lines and read them out; it has no request that changes or removes one. Each journal has a key of its own: whoever holds the one of the door cannot write into the books of the till. A line that is no line of ours is refused, and one that stands there all the same is a damaged line, not a crash. "The keeper is away" and "its disk is away" never count as "the journal is lost" | | `Keeper.OnlyGrows`, `Keeper.AwayIsNotLost`, `Keeper.RestoreFromTheOtherMachine`, `Keeper.KilledInTheMiddle` |
| SHELL-16 | A journal of any size is opened: read in pieces, compared with the database before the lock, written in batches; one write to the disk serves all who wait. While it runs a program also remembers what stood in the journal: database and journal put back together are noticed (without a new life nothing may be missing). A person who opens writes down which damaged lines they have seen; every other one shuts | | `Large.*` |
| SHELL-6 | A torn or doubled line in the journal harms nobody: each line carries a checksum and its number. A line that nobody can read and that does not stand whole further down is damage, and opening says so (SHELL-5) | | `Journal.TornAndDoubledLines` |
| SHELL-7 | Time and random numbers are handed in. No rule asks the clock of the PC | | `Shape.NoClockInRules` |
| SHELL-8 | Two copies of the program run from the first day; nothing lasting lives in memory | | all tests use both copies |
| SHELL-9 | The program never changes the database's form; steps are files, run by a command (`Door migrate`), each once, by a database user of their own. Its database user cannot change or delete the journal rows. While steps are missing the program is shut, a start and an opening after a restore name them, and it opens by itself when they have run; steps it does not know are no harm. A step that is on main never changes, and a new one has a higher number (`tools/steps.sh`) | faults `opensWithoutSteps`, `restoreWithoutSteps` | `Shape.*`, `Migrating.OldPlaceComesUp`, `Migrating.RestoreWithoutSteps`, `Migrating.TwoPeopleAtOnce` |
| SHELL-18 | Steps run while people play. A step waits a second for a table that is busy, then it stops; nothing of it stays, and it can be run again. One that takes longer than 5 seconds in all is ended too, for it may hold a table. An index on a large table is made beside the players, in a step of its own outside a transaction (`*.outside.sql`: remove it if a first try left it broken, make it), and nothing else may stand there | faults `waitsForEver`, `longStepGoesOn`, `halfAStepStays`, `anythingOutside` | `Migrating.PlayersPlayOn`, `Migrating.BusyTableStopsTheStep` |
| SHELL-10 | It refuses to start with a missing, short or example key, and when nobody said whether this is the real place. In the real place there are no test logins | | `Start.*` |
| SHELL-11 | Every request leaves a trace from the call to the commit, without tokens, tickets or store numbers in it | | `Trace.*` |
| SHELL-12 | Every "no" has a name from the list in the contract. The database being away, or only reading, is `try-again` with seconds, never a naked error, and never a yes for something that is not in it | fault `readOnlyIsNaked` | `Contract.*`, `Crash.DatabaseAway`, `Health.DatabaseTakesNothing` |
| SHELL-17 | Door and till say by themselves whether somebody may be sent to them. `live` = the program answers. `ready` = the gate is open and the database, asked as every request asks it (SHELL-4), answers and takes something in; else 503 with `shut` or `try-again`, within 5 seconds, and yes again without a restart. Nobody hears more than that name. The database is looked at at most once a second, one look at a time, and nobody waits longer than 2 seconds for it. `well` stays as it was: always 200 | faults `readyWhileShut`, `readyWithoutLooking`, `trustsTheOldLook`, `looksPileUp`, `looksBesideTheOld`, `looksEachTime`, `keepsItsConnection`, `waitsForTheFrozen` | `Health.*` |

### DOOR: who you are, and that you still are
Class dangerous: a hole here opens every account.
**For the player:** starts the game and is in; a lost answer never locks him out; "end all sessions" works at once.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| DOOR-1 | One login of the outside (store number) leads to one account, for ever, also when 200 first logins come at once. The account number is random and tells nothing | `door.qnt` OneAccount, fault `twoSteps` | `Door.TwoHundredFirstLogins` |
| DOOR-2 | A ticket counts when it is the store's, for our game, at most 5 minutes old, carries a one-time number of ours, and that number was not used, nor made before a restore. Else `ticket-bad`, `wrong-game`, `ticket-old`, `ticket-used` | `door.qnt`, fault `ticketTwice` | `Door.Ticket*` |
| DOOR-3 | We ask Store nothing at login: the encrypted ticket is opened here | | `Shape.NobodyIsCalled` |
| DOOR-4 | The way in lasts 15 minutes, the refresh 30 days from the login and no longer. A refresh token is good once; the old one works 60 seconds more, because answers get lost | `door.qnt` | `Door.Refresh*`, `Later.*` |
| DOOR-5 | An old refresh token shown after those 60 seconds ends this whole session, the thief's and the owner's. Shown within them, it takes back everything that came out of the first asking, and showing any of that ends the session too. So two people never live side by side on one stolen refresh token. **Limit:** the way in that was handed out first still works until its 15 minutes are over | `door.qnt` TheftIsSeen, OneLiving, faults `keepsChain`, `graceForBoth` | `Later.StolenRefresh`, `Door.ThiefWithinGrace`, `Door.ThiefWithTheNextToken` |
| DOOR-6 | **Every use** asks the database: account there, not shut out, same stamp, session not ended. It is asked in the same transaction as the act, with the account's row held | `door.qnt` OutMeansOut, fault `onlyAtLogin` | `Bans.*`, `Door.LogoutIsNow` |
| DOOR-7 | Ban and "end all" change the stamp. A session from before never comes back, not even when the ban ends, and not one whose login was under way meanwhile | `door.qnt` NeverBack, fault `noStamp` | `Bans.LoginDuringBan` |
| DOOR-8 | Only hashes of refresh tokens and server keys lie in the database | | `Door.OnlyHashes` |
| DOOR-9 | Whoever is shut out stays out with a new account: a keyed hash of his login is kept until the ban ends. Who deletes himself first is still reached: the hash stays 30 days with the old account number, he is told so, and a ban on that number hits the login and whatever account uses it, also after a second deletion or a restore. First logins of one person queue | | `Bans.Delete*`, `Bans.FirstLoginsDuringBanAndDeletion`, `RestoreOld.BanFindsTheAccountTheCopyKnows` |
| DOOR-12 | What is over is removed, however much of it there is: ended bans, kept hashes, one-time numbers, tokens, sessions. It goes in batches that each commit by themselves, beside the list of cities and never before it. A row that somebody holds is left for the next time, so two copies never wait for each other. A used refresh token stays as long as its session could (DOOR-5), a hash as long as a ban or the 30 days need it (DOOR-9) | faults `allInOneBatch`, `listWaitsForTheSweep`, `waitsForHeldRows`, `usedTokenGoes`, `keptHashGoes` | `Sweeping.EndsHoweverMuchThereIs`, `Sweeping.NobodyWaits` |
| DOOR-11 | After a restore nobody is logged in; the next Store ticket lets him in again | `restore.qnt` ThiefStaysOut, fault `keepsSessions` | `Restore.WholeStory` |
| DOOR-10 | The test login and the stand-in for Store exist only where the program does not run for real | | `Start.*` |

### COMMUNITIES: whose server is this, and is it alive
Class normal.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| COMM-1 | A person registers a community and gets its number and, once, its key. At most 3 living ones per account, also when 200 requests come at once | `rights.als` | `Communities.AtMostThree*` |
| COMM-2 | The same request number twice makes one community. The second answer says so and shows no key; who lost it asks for a new one | | `Communities.SameRequest` |
| COMM-3 | Only the owner changes the key or closes it. The old key is dead at once, also for a question that is on its way. A change carries a request number: asked twice, it makes one key, and only the first answer shows it | `rights.als` | `Rights.CellByCell`, `Communities.NewKey*` |
| COMM-4 | A server reports every 30 seconds or as we tell it; 90 seconds silent and it leaves the list. Signs of life lie in one table without log that both copies of the program read; the lasting tables are never written. The answer says for passes, for trips and for orders, each for itself, whether they work: one part that is down is no sign that all of us are | | `Later.SilentServerLeavesTheList`, `Leaving.EachPartForItself` |
| COMM-5 | Addresses in the list have their kind in front: `ip:203.0.113.7:7777`, `ip:[2001:db8::1]:7777`. The network address is the one the report came from, only the port is told, so nobody can point players at a stranger's machine that way. An address at a relay (kinds in the setting `Relays`) is what the server says; there KEY-5 protects. A kind a program does not know it leaves alone | | `Communities.AddressIsTheirs`, `Pass.AddressesHaveAKind` |
| COMM-6 | The list is made ready every 5 seconds; asking for it costs the database nothing. It is one signed text, for everybody the same, with the 1,000 fullest cities, fewer if they do not fit into 1 MB (a signed text has at most 1.4 MB; parts come later); until the first one is made: `try-again` | | `Crash.DatabaseAway` |
| COMM-7 | **News** for a community (banned, ban over, gone) carry a number that only rises. "Everything after N" never skips one, also when two are written at once: the community's row is held from taking the number to the commit. Numbers jump after a restore (COMM-8), so the signed text itself says after which number it begins, and a server that has not read so far does not take it (`orders-missing`); the numbers in it rise, and it ends where its last one stands | `pass.qnt` NothingSkipped, faults `sequence`, `skipsAHole`, `holesWithinAnAnswer` | `News.*`, `Pass.LateNews`, `Pass.NothingMissing` |
| COMM-10 | News leave us only when their journal line is written, and never past one that is not. Else a restore gives the same number to other news, and the server never asks for it again (found by the model) | `restore.qnt` NewsGoOn, fault `newsBeforeJournal` | `Journal.AwaySaysSoAndNewsWait` |
| COMM-8 | After a restore the next news number is higher than any ever given | `restore.qnt`, faults `sameLife`, `lifeFromCopy` | `Restore.WholeStory` |
| COMM-11 | A new community is in the journal with its owner. A restore from an older copy brings it back under the same number and key, and its owner gets his number back when he logs in | | `TripsAlone.StormWithRestore` |
| COMM-12 | In its sign of life a city also says which content it runs, its network number, what it is like (bits: mods, a private PC, its owner sees addresses, no word of ours, on trial, newcomers by a platform, asks the platform, has goods for its players), who runs it, until when, and its state (open, full, closing, on trial). All of it stands in the list as the city says it: we vouch for none of it. The owner's own words are left out if they are longer than 40 letters or hold a line break. Bits are only added, and a program leaves alone what it does not know | | `Words.SaysOfItself` |
| COMM-9 | A community of a banned owner leaves the list, but it still gets its news | | `Bans.Owner` |

### PASS: into a city, also while we are away
Class dangerous. **For the player:** he joins for 72 hours although our backend is dead.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| PASS-1 | Each community knows a person by another number, fully random, for ever the same one there. The server never sees the account number or the store number | `rights.als` NoLink | `Pass.TwoCommunities`, `Pass.TwoHundredAtOnce` |
| PASS-2 | A pass names one community, one person number, one key of the player, start and end (72 hours). For another community it is worthless: `pass-other-server` | `pass.qnt`, fault `anyServer` | `Pass.*` |
| PASS-3 | The server checks it with no network: only ES256, never what the pass itself says; unknown or withdrawn key is no | | `Pass.Oracle` |
| PASS-4 | The player proves that he holds his key by signing a fresh random number of the server **together with the key of the city he sees**: a false city cannot use his proof at the real one. A copied pass is worthless. He may show his own as often as he likes for 72 hours | `pass.qnt` OnlyTheHolder, faults `noProof`, `noCityKey` | `Pass.CopiedPass`, `Pass.FalseCityPassesOn` |
| PASS-5 | The player's key is made for this community alone, so two owners cannot match people by it. One key for two communities is refused: `key-used-elsewhere`; also a key he has changed since | `rights.als` NoLink, fault | `Pass.KeyPerCommunity`, `Pass.NewKeyKeepsTheNumber` |
| PASS-6 | Whoever is banned or gone gets no pass, and every community that ever gave him a number hears of it, also when pass and ban come at the same moment | `pass.qnt` EverybodyHears, fault `noLock` | `Bans.PassDuringBan` |
| PASS-7 | A server that reads the news refuses him from then on; one that is cut off can be wrong for 72 hours at most. The news of a ban carries its end, and the server lifts it itself; "ban over" is only sent when staff lift it early | `pass.qnt` AtMost72 | `Bans.OldPass`, `Later.BanEndsByItself` |
| PASS-8 | A server's clock set back does not make old passes good: the latest time it ever knew, moved on by the time its program runs and saved, counts as the least. A clock that ran ahead is put right by the next news, and once we told the time no clock far ahead of it is believed. Each question to `news` carries a random word, and the signed answer repeats it: only such an answer, within a minute, says what time it is now; any other one can only say that it is not earlier. A clock a little ahead ends no ban early. **Limit:** machine off, clock wrong and no contact with us, all three, is not caught | `pass.qnt`, faults `believesClock`, `anyAnswerSetsTheClock`, `answersNeverGetOld`, `ourTimeGoesBack`, `fourMinutesEarly` | `Pass.Clock*`, `Pass.LateAnswerAfterAStart`, `Pass.EndsOfBans` |
| PASS-10 | A pass names our life (the number of our restores). A server that has heard of a newer life wants a fresh pass: `pass-renew`. Else a player whose number we forgot in the restore could never be reached by a ban | `pass.qnt` EverybodyHears, fault `oldLife` | `Restore.WholeStory` |
| PASS-9 | Two pass keys are valid at once; a new one works without a restart of anything. The signed list of keys comes with every answer to `news`; a withdrawn one is dead as soon as the server hears of it, see KEY-3 | | `Keys.*`, `Pass.LateKeys` |

### KEYS: what we have signed
Class dangerous. **For the player:** nobody but us can say who is banned, which cities there are and what key they have; not even who has broken into one of our programs, once we withdraw its keys.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| KEY-1 | Every text we sign has one form (JWS, ES256 only; kind in the head; our name, receiver, number, time in the body). Each kind has keys of its own: the key for orders cannot sign a pass or a list. No name may stand in a text twice, and none that we need may be missing. Checked in one order, and the first that fits is said: `too-large`, `broken-text`, `unknown-kind`, `wrong-key`, `other-city`, `not-newer`. A field nobody knows changes nothing. Whatever arrives, the answer is one of these words and never a crash | faults `anyKind`, `anyMethod`, `halfTexts`, `lettersThatAreNone`, `doubleNames`, `othersText` | `Signs.*`, also with the examples of the other side |
| KEY-2 | Which keys count says only a list signed by one of our two roots. The open roots stand in the program of the city and the player; the secret ones never lie on the server, and our program does not start when one lies beside its keys. A list with one key under two names, with a root as a key or with a key that is none is no list. An older list never takes the place of a newer one | faults `anyKeyMakesLists`, `olderListWins`, `oneKeyTwoNames` | `Signs.OnlyARootSaysWhichKeysCount`, `Pass.LateKeys` |
| KEY-3 | A withdrawn key stays withdrawn for ever, also when a later list leaves it out, over a restart, and when we hear of it from an older list; in the city as in our own program, which keeps the newest list and all withdrawn names beside its keys, for all copies of it together. Is that file damaged at a start, it signs nothing until a person has looked | faults `withdrawnComesBack`, `olderListSaysNothing`, `aStartForgets`, `aDamagedMindIsEmpty` | `Signs.OnlyARoot*`, `Pass.LateNews`, `Keys.NewAndWithdrawn` |
| KEY-4 | We sign with the first key of the list that is not withdrawn and whose other half lies with us and fits. One file that cannot be read puts out this key only. A list that is broken or not from a root changes nothing. No key for a kind: we are not ready, and say `try-again` | faults `signsWithADeadKey`, `oneFileStopsAll`, `keyNotCompared` | `Keys.NewAndWithdrawn` |
| KEY-5 | Each city has a key pair of its own; the secret half never leaves its machine. The open one is told at `register`, stands in the signed list of cities and in the answer to `pass`. The key a player signs is the one the encrypted line was opened with, never one that is only told: the open key is known to all. Whoever answers under another one is not this city. **This check is the game's;** here only the proof is tested. The owner can change it together with the secret (`new-key`); the restore knows it | | `Pass.FalseCityPassesOn`, `Pass.NewOpenKey`, `Restore.WholeStory` |
| KEY-6 | A new list reaches a city also without us: each player gets it with his pass and hands it over. Is a key withdrawn that signed what a city knows (orders, bans, our time, our life), somebody else may have written it: the city asks for everything anew, page after page, and the old counts until the whole is there. What it refuses leaves nothing behind | faults `theThiefsWordStays`, `theOldGoesAtOnce` | `Pass.StolenOrdersKey`, `Keys.NewAndWithdrawn` |

### BANS and DELETION
Class dangerous.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| BAN-1 | Ban, dead sessions, news to all his communities and the journal line are one transaction: all or nothing | `door.qnt`, `pass.qnt` | `Kill1.*` to `Kill4.*` |
| BAN-4 | Lifting a ban carries a number of its own: sent again late, it does not lift a ban made since. A ban too: sent again late it does not come back. The number of one act with another account is `bad-request` | | `Bans.Late*`, `Bans.UnbanOf*`, `Bans.BansOnOldAndNewNumberAtOnce` |
| BAN-5 | Of several bans on one login the one that ends last counts, for him and in the news; lifting one leaves the others | | `Bans.ShorterBanLeavesTheLonger`, `Later.BanOutlivesTheKeptNumber` |
| BAN-2 | Every ban has a reason, an end or "for good", and who did it. The player hears `banned` with the end and the number of the ban | | `Bans.Says` |
| BAN-3 | Only staff ban or delete somebody else, and only over a port that the internet does not reach, with a key of its own | `rights.als` | `Rights.CellByCell` |
| DEL-1 | When his days are over (DEL-8), or staff say so, one transaction removes account, logins, sessions and person numbers; every community where he was hears `gone` with his number there, also when only a restore replays it | `door.qnt` | `Deletion.EverywhereAndInNoTable`, `RestoreOld.WhatTheCopyDoesNotKnow` |
| DEL-2 | Afterwards nothing in the database holds his store number or account number, except the journal rows, the keyed hash of DOOR-9, and the books of the till, which keep his account number (not his store number) as books must | | `Deletion.EverywhereAndInNoTable` |
| DEL-3 | Whoever owns a community closes it first: `owns-community` names them. When staff delete him, his communities are closed with him | | `Deletion.Owner` |
| DEL-4 | Deleting twice says yes twice. Coming back later is a new person with new numbers | | `Deletion.EverywhereAndInNoTable` |
| DEL-5 | A deleted person stays deleted after a restore | `restore.qnt` DeletedStaysOut | `Restore.WholeStory` |
| DEL-6 | Who still has coins, or an order that may be paid already, is asked first (`has-coins`); he has to say that he knows they go with him. While the till is away nobody is deleted by himself. Nor by a door that was not told where the till is, once anybody had a purse there: the database says so, also after a restore (staff can still delete him). Where nobody ever used a till nobody is asked | fault `missingTillOwesNothing` | `TillDoor.CoinsDoNotVanishUnasked`, `TillDoorAlone.TillAway`, `TillDoorAlone.TillNotNamed`, `TillDoorAlone.TillNotNamedAfterARestore`, `TillDoorAlone.NeverATill` |
| DEL-7 | "Delete me" locks him first, for 7 days. He gets a number and the day; asking again gives the same two. Each wish has a request number, and `me/stay` names the deletion it ends: a letter that comes late makes no new wish and ends no newer one, and nobody can say a word about the deletion of somebody else. Whoever was given a pass in the same moment is known to the city that hears `locked`. From then on nothing of him works (`being-settled`, with number and day); he can only look, log in and out, and take it back with `me/stay`. His communities hear `locked` with the number at once and keep everything of him. Taken back: they hear `deletion-cancelled` with that number, and it changes nothing where another deletion is open. Staff can take it back for him | `leave.qnt` OldWordsOpenNothing, CityKnowsTheSame, faults `oldWordOpens`, `lateAskIsNew`, `stayNamesNone`, `lockedMayPlay`, `looksBeforeItHolds`, `gateLetsTheLockedIn` | `Leaving.HeTakesItBack`, `.PassDuringTheWish` |
| DEL-8 | We alone count the days; a community never does. When they are over he goes as in DEL-1, and `gone` carries the number. Who took it back in time stays, also when both come in the same moment: "yes" to `me/stay` and `gone` never both. A wish, its end and its number are in the journal: a restore that forgot his account still lets him go on his day, and lets him come back as himself until then. After a lost journal nobody knows who took it back: everybody has his 7 days again, and `me/stay` tells his communities even if we know of no wish. It does not wait for the list of cities | `leave.qnt` HisLastWordCounts, faults `doesNotLookAgain`, `restoreForgetsTheWish`, `wishNeedsHisAccount`, `aDayEarly`, `lostJournalKeepsTheDay`, `comesBackAsAnother`, `waitsForTheList` | `Leaving.GoneWhenTheDaysAreOver`, `.InTheLastMoment`, `.AWishOutlivesARestore`, `.AWishAndALostJournal` |
| DEL-9 | A community that does not hear us any more takes our last word as a file, brought by the player or its owner: signed with a key of its own kind, for one community, one person, one deletion. Whoever has the number fetches it, also without an account. It opens or erases only where this deletion is open: else `no-such-deletion` | fault `fileForAnyDeletion` | `Leaving.HeTakesItBack`, `.GoneWhenTheDaysAreOver` |

### TILL: coins for money, things for coins
Class dangerous. A program of its own with a database user, keys and a journal of its own. Only the door and staff reach it. The shop that takes the money is a stand-in (`src/PretendShop`) with bad days on purpose; it shares no code with our books.
**For the player:** what he paid for he gets, once, also when the shop, the network or we fall over in between. **Not here:** a real shop, taxes, other currencies, handing coins to somebody else (never), paying coins out (never).

*Lot* = the coins of one order or one gift. *Spending* = a thing taken for coins, with the lots that paid for it.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| TILL-1 | One order is credited once, whoever tells us and however often: his own asking, our question, the shop's report. The same request number is the same order | `till.qnt` LotsAreWhole, fault `countsTwice` | `TillBuy.CoinsOnceHoweverOftenHeAsks` |
| TILL-2 | Our row and the line in the journal stand before the shop hears of an order. So an order that was charged is always known to us, also after a restore | `till.qnt` NobodyPaysForNothing, fault `orderNotLogged` | `TillRestore.JournalAway`, `TillRestore.FromTheJournalAlone` |
| TILL-3 | What the shop answers to an order to do something counts for nothing: afterwards we ask what is true. No answer means: ask again later, never "it failed" | `till.qnt` (answers may be lost) | `TillTrouble.ShopHasBadDays` |
| TILL-4 | The shop's report is read again and again, by the shop's clock and with an overlap: it finds what no question of ours finds. An order we do not know, sums that cannot be true, or a state we do not know, credits nothing, frees nothing, and goes to staff; an order still open ends as `failed`, and coins whose money seems to be back are frozen until the shop says something that fits and a person has judged every such word he was shown (a word judged once never comes back); the doubt lasts through a wish, a "no" and a restore, and also when it comes before the first credit. The wrong sum itself is not kept, so a real part that goes back later is still noticed. A line that cannot be booked hides none after it | | `TillBuy.ShopSaysSomethingElse`, `TillTrouble.BrokenLineHidesNothing`, `TillBack.BankTakesItBack`, `TillBack.DoubtStaysUntilJudged`, `TillRestore.DoubtComesBack` |
| TILL-5 | "Paid back" is the last word about an order. The rest of the lot goes, every thing it helped to pay ends whole, other lots get back what they had paid towards it. The old request does not take the thing a second time | `till.qnt` NothingForNothing, EndedStays, faults `othersLose`, `keepsTheThing` | `TillBack.UndoesTheWholeSpending`, `TillBack.BankTakesItBack` |
| TILL-6 | A thing is paid whole or not at all, oldest lot first, once per request, also when 200 requests come at once. He says how much it may cost at most; for money he says the price he saw | `till.qnt` LotsAreWhole | `TillSpend.TwoHundredAtOnceSpendWhatIsThere`, `TillSpend.SameRequestIsOneThing`, `TillBuy.PriceHeSaw` |
| TILL-7 | Giving back: the lot is frozen and the wish written, here and in the journal; then the shop is called. Silence = the same call later. Before each call we ask whether the money is gone already, so it is not asked for twice, and whether it is our sum. There is no second road for the money. A "no" of the shop frees the coins, and he cannot ask again; if a part went back before, a person looks. A payback in part does not end a wish. An answer with a piece missing is silence, never a "no" | `till.qnt` OnePayBack, FrozenIsFrozen, WishStays, faults `secondRoad`, `newNumber`, `spendsFrozen`, `wishNotLogged` | `TillTrouble.WishWaitsForTheShop`, `TillTrouble.ShopSaysNo`, `TillTrouble.NoAfterAPart`, `TillTrouble.PartDoesNotEndAWish`, `TillTrouble.BankWasFaster`, `TillTrouble.WrongSumIsNotPaidBack`, `TillBack.TwentyAskAtOnce` |
| TILL-8 | The journal holds every order, credit, spending with its lots and how much of each, wish, no and payback. After a restore the books are the same as before, worked out from the copy and the journal alone, and what the shop did meanwhile is asked for. A line that fits nothing goes to staff and holds up nobody | `till.qnt`, faults `yesBeforeLog`, `spendNotLogged`, `backNotLogged`, `forgetsRequests`, `opensAtOnce` | `TillRestore.FromTheJournalAlone` |
| TILL-9 | The books are checked every hour in one question: each lot = what is free + what living things took of it. The sales are open for 36 hours after a clean check, or after the shop's report was last read to its end if that is longer ago, and shut by themselves when one of the two does not come again, or at once when a check is not clean. One copy checks at a time; after sums that ran into their time limit each copy waits a minute, then two, at most an hour. After a restore nothing is sold before the shop's report was read to its end. What a person shut stays shut, also after a restore. While they are shut nobody is charged, also not for an order that is open (a call that is out in that very moment still counts) | faults `silentShopSells`, `bothCheckAtOnce`, `asksEachSecond`, `pauseStaysShort`, `wrongIsPutOff` | `TillTrouble.SalesNeedCleanBooks`, `TillTrouble.SilentReportEndsTheSales`, `TillTrouble.CheckThatTakesTooLong`, `TillTrouble.WrongBooksAreNotPutOff`, `TillTrouble.ShutTakesNoMoney`, `TillRestore.ShutStaysShutAndALineIsMissing` |
| TILL-10 | More than 20 paybacks in an hour that nobody here asked for: the rest is frozen until a person says so, however long that takes; it can never be freed by mistake, because that money is gone. A payback in part always goes to a person; he says how much he saw go back, the shop is asked once more, and if it is more by now he looks again (`amount-changed`). A word of the shop that does not fit our order frees nothing | | `TillTrouble.FloodOfPaybacks`, `TillBack.PartGoesToAPerson`, `TillBack.WordThatDoesNotFitFreesNothing` |
| TILL-11 | Coins and cents are whole numbers. A sum too large stops the act, in the program and in the database; nothing wraps around, nothing falls below zero. One purse has a limit (50,000 coins, with what is under way and with gifts) for what comes in; what comes back to him from a payback is never refused for it. An order given up after a day is not charged any more | | `TillTrouble.SumsNeverWrap`, `TillBuy.PurseHasALimit`, `TillTrouble.OldOrderIsNotCharged`, `TillSpend.Gift` |
| TILL-12 | Nobody hears yes before the journal has it. Killed at any moment, what was answered stays true | `till.qnt` PaidStays, ThingStays | `TillRestore.KilledInTheMiddle`, `TillRestore.JournalAway` |
| TILL-13 | The till believes only the door about who is asking, and only staff may give coins. Its database user sees nothing of the door, the door's nothing of the till, except whether anybody ever had a purse there (DEL-6). A community's server can do nothing here | `lots.als`, 5 faults | `TillSpend.OnlyDoorAndStaff`, `TillSpend.NobodyElsesOrder`, `TillSpend.Gift` |
| TILL-14 | The player asks the door, the door asks the till in his name. Who pays is written into the journal with the keyed hash of his login first: after a restore that forgets his account he gets the same number, and with it his coins | | `TillDoor.BuysAsHimself`, `TillDoorAlone.PayingKeepsTheNumber`, `TillDoorAlone.TillAway` |

Refusals: `sales-shut`, `shop-away`, `price-changed`, `no-such-ware`, `purse-full`, `not-enough`, `no-such-order`, `not-paid`, `frozen`, `too-late`, `has-coins`, `too-many`, `journal-away`.

**Checked on 23 December 2026:** `till` 35,730 states and 13 planted faults, `lots` up to 4 of each and 6 steps and 5 planted faults, all caught. **What the models do not say:** more than two orders and two things, part paybacks, two copies of the program at once.
**Assumed of the shop:** asked twice to pay back the same order number, it pays once. To be shown with the real one.
**Assumed, not decided:** 14 days to give back, 5 orders under way, 20 paybacks an hour, 36 hours, 50,000 coins.

**Checked on 23 December 2026:** 3 Quint models (TLC, every state) and 1 Alloy model. The right design holds: `door` 1,228,002 states, `pass` 11,926,806, `restore` 2,640,927, `rights` up to 4 of each and 6 steps. 22 + 7 planted faults, all caught. Run: `models/run.sh all`, `models/run-alloy.sh`. **What the models do not say:** more than 2 requests at once in one login, more than 2 cities, more than 3 bans and deletions, anything about OpenIddict's own code or PostgreSQL's.

### TRIP: one character goes to another community and is never in two, and never lost
Class dangerous. Part of the door (`src/Door/Travel`). We are the *centre*: we alone decide which city has a character. The cities ask, we answer; we never call a city.
**For the player:** he walks out of one city and stands in the other. If that one dies, he is home two hours later at the latest, by his own wish or without it. **Not here:** visiting (joining another community as somebody new needs no trip), goods and money (never travel), trips between communities of two owners, what "the game has ended" does.

*Home* = the community that owns the character. *Number* = the hand-over number of a character: home raises it by one when he leaves; it never falls. *Call* = one request of a city about a group, with a number made by the city. *Life* = how often a city was put back from a copy. *Permission* = our word that a city may use the guests it names for one hour.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| TRIP-1 | At any moment a character is awake in one community at most, also when letters are lost, doubled or late, when a city is put back, and when we are | `handover`, `permission` OneAwake | `Trips.Storm`, `TripsAlone.StormWithRestore` |
| TRIP-2 | A call is decided once, for good, and the same call hears the same answer for ever, also after a restore. A no is as final as a yes. The number of everybody it was decided about stays raised after both. Whom a no does not name we do not know: he has not left | OneAnswer | `Trips.SameAnswer` |
| TRIP-3 | A group goes whole or not at all. We say yes only after the target has written down places for all of them (`reserve`). No answer of the target within 60 seconds, counted from when we first heard the call = no; after our own time was in doubt every open call is over | RoomForAll | `Trips.FourFriends`, `Trips.SilentTarget` |
| TRIP-4 | The target gave the places back before our yes reached it: everybody who still stands there under the number of that yes goes home, one number higher. If our own time was in doubt meanwhile, only after the two hours | NobodyLost | `Trips.PlacesGivenBack` |
| TRIP-5 | Going home needs nobody's yes: a city sends its guests home by telling us, and the player himself calls home from his own login (`trips/home`). "Noted" is said when it stands in the journal; from then on no permission names him. A common way home is judged person by person: whoever still stands there under the number before goes, whoever is home already (or stands under another number) is passed over, and the call gets its final yes in every case. Whom an older life may still use stays too, under his old number: the answer says that he is still there, and a new call asks for him. If that is so for all who stand there, the call is refused, not ended: `older-life-runs` | NotedCounts | `Trips.CallsHome`, `Trips.FriendsGoHomeEachByHimself` |
| TRIP-6 | A permission lasts one hour, counted by the city's running clock from the moment it asked: we send that moment back. It names only guests the city itself named and whom we have there under the same number; the others it tells the city to drop | OneAwake, `countsFromArrival` | `Trips.Permission` |
| TRIP-7 | A city's clock that ran less than 3/4 or more than 4/3 of ours over at least a minute gets no permission (`clock-differs`); nor does a city we cannot compare yet. We count from the moment we gave a stamp, the city from the moment it heard it: a late letter can only make its clock look slower | `clocksUnchecked` | `Trips.ClockDiffers`, `Trips.LateLettersHideNoSlowClock` |
| TRIP-8 | Every guest is home two hours after the last permission that named him (never named: after our yes), whether he called or not, whoever else gets permissions. Guests of a city that was put back stay until ten minutes after its older life must be silent (TRIP-9) | HomeInTime | `Trips.DeadCity` |
| TRIP-9 | A city that was put back names its new life itself, a name nobody can guess, and asks what we know (`trips/know`): we confirm that life and never give one of our own. It also says which life it knows. A question that a newer one has overtaken makes none, and a life that is over never comes back (`old-life`, with the name of the one that counts). The first life we hear from a city is its first, and stands in the journal like the others. Nothing its older life sends counts from then on (`old-life`); the new one gets no permission until two hours after the last one of the older (`older-life-runs`), nor does it send home a guest whom the older one may still use. We can forbid an older life its guests, not its own people: an owner who lets two copies of his city run has them twice | `newLifeAtOnce`, faults `lifeComesBack`, `anyBeforeWill`, `firstLifeNotLogged`, `firstWordsNotHeld` | `Trips.CityPutBack`, `.TwoFirstWords`, `TripsAlone.OnlyTheJournalKnows` |
| TRIP-10 | After our own restore, after more than 10 minutes away and after a jump of our clock every permission counts as given now. Place, number, answers, calls home and lives come from the journal, also for characters and communities made after the copy. The time is the clock of the database, one for all copies of the program. If the journal is lost, trips stay shut (`trips-shut`) until staff open them, two hours later at the earliest (`too-early`), and which life of a city is the newest we do not know: every city hears `old-life` without a name, and tells us its own again with `trips/know` | `answersFromCopy`, `forgetsWhen` | `TripsAlone.StormWithRestore`, `TripsAlone.WeWereAway`, `TripsAlone.JournalLost` |
| TRIP-11 | What waits for a city is worked out from our tables each time it asks (`trips/work`), until it says it is done; it asks every 5 seconds, every second while something is open. Its own calls it sends again itself until it has the answer. So no letter can be lost, and none leaves before its line is in the journal | | `Trips.Storm` |
| TRIP-12 | The answer to `trips/know` goes in parts of at most 1 MB, all of one moment: its head says how many, how many bytes, and the sum of the whole. Each part can be asked again (`trips/know-part`). A new question makes a new revision and ends the older one (`no-such-revision`). A city takes nothing over before the whole is there and the sum fits; what changed since comes with `work` and `permission` | faults `partOfAnotherMoment`, `sumNotLookedAt` | `Trips.ManyParts`, `Trips.CityPutBack`, `Trips.Storm` |
| TRIP-13 | The target is asked about people it can name: whoever was never there gets his number there before it is asked, the same his first pass will name, and it stands in the journal. If it does not let somebody in (`not-welcome`), all of the group stay; the answer tells the others only who, and he alone reads why from his own login (`trips/where`, the last ten). Whoever is banned or about to be deleted is turned away by us in the same words, before the target is asked and again before the yes | faults `bannedMayGo`, `bannedMeanwhile`, `numberNotLogged`, `twoFirstNumbers`, `whyForAll`, `turnedNotLogged` | `Trips.FirstVisitIsATrip`, `Trips.NotWelcome`, `Trips.BannedGoesNowhere`, `TripsAlone.OnlyTheJournalKnows` |

**How a trip goes:** home writes "leaving" and the raised number, then sends `leave`. The target sees it in `work`, writes places down and sends `reserve`: this is where we decide. Home sees the answer in `work` (or by sending `leave` again) and says `done`; the target sees "come", takes them in and says `done`, or says that it has given the places back. A guest sleeps until a permission names him. Home again: the target sends `return` with the number raised by one; home sees "awake again, number n" in `work`.
**Paper:** two models of the whole contract between the cities and us (home, target, centre), with 17 and 11 planted faults, are kept with the contract, not here.
**What a city must do:** it writes down first and speaks then; a call goes out again until it is decided; it believes about a character only what has a higher number than it has, or the answer to its own call. `tests/Towns.cs` is such a city.

### LOOKS: what somebody may wear
Class usual: it moves no money and no thing. `src/Door/Front/Purse.cs`, and in the city `CityGate.Looks`.
**For the player:** his coat is his in every city, also while we are away, and no city learns what he paid for it.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| LOOKS-1 | His PC fetches a signed statement for each city that knows him (kind `statement`, a key of its own, 30 days): one row for each thing he has, with a name that is random for this city. No price, no date, no number of an order or of his account, and nothing that two cities could compare: of the time only the day, and a number that starts elsewhere for each. His PC asks when he goes to a city, not for all at once. If the till cannot be asked, or if this door has none, it is `try-again`, never "he has nothing" | faults `sameNameEverywhere`, `sameMomentEverywhere`, `noTillNoCoat`, `saysNothingInsteadOfWait` | `TillDoor.WhatHeMayWear`, `TillDoorAlone.TillAway`, `CallsAlone.NoTill` |
| LOOKS-2 | The city takes it only for this person, and never an older one in place of a newer one. Its number rises with our time (the clock of the database) before we looked: what was taken back before is in no statement with a higher number. Under a withdrawn key it counts nothing, and its number neither | faults `olderOneWins`, `anybodysLooks` | `TillDoor.WhatHeMayWear`, `TillDoorAlone.TakenBack` |

### BULK: orders about no person
Class dangerous: a stolen key of ours could stop every city at once. `src/Door/Communities/Bulk.cs`, and in the city `CityGate.IsBack`.
**For the player:** a file that turned out to be harmful is out of all cities within minutes, also of one that starts only next week.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| BULK-1 | Two orders go to all cities: `file-called-back` (by the SHA-256 of the file) and `build-dangerous` (by the version of the program). They come as news, and hold a text of the kind `bulk`, signed with a second key that is on none of our machines: our program does not start when one lies beside its keys. The city looks at both signatures, and only the inner text says what is called back. Without a good one the order counts nothing, its number is taken all the same, and the news after it come through. The text is kept: if its key comes to the city after it, it counts from then on. A page of news never grows past what a signed text may have | faults `oneKeyIsEnough`, `lateKeyLosesIt`, `pageTooLong` | `Calls.OnlyWithTheSecondKey`, `Calls.KeyComesLater`, `Calls.ManyFit` |
| BULK-2 | The signed text says from when on it counts, at most 30 days ahead. A city that has not heard us since its start waits until our time is certain: what we told it before, or five minutes after its own clock. Until then the owner sees it, and we can notice a stolen key: withdrawn, everything it signed counts no more, also what has begun to count | faults `countsAtOnce`, `clockAheadCounts`, `deadSecondKeyCounts`, `olderListNotSeen`, `forgetsOurTime` | `Calls.ToEverybody`, `Calls.KeyComesLater` |
| BULK-3 | Every city that is not closed gets it, also one that registers later or in the same moment | faults `newOnesHearNothing`, `noLockAtRegistering` | `Calls.ToEverybody`, `Calls.WhoeverRegistersNow` |
| BULK-4 | Staff take a city out of our list, for good or until a day, and back; it hears so (`lost-place`). Its players come in as before | fault `hiddenStaysInTheList` | `Calls.OutOfTheList` |
| BULK-5 | All of it stands in the journal: after a restore every city has it still, and the ones that had heard it already may hear it once more | fault `callNotLogged` | `CallsAlone.WeWerePutBack` |

### WORD: the hourly word of a city
Class usual. `src/Door/Travel/Stays.cs`.
**For the player:** a city whose whole machine was put back from a copy of yesterday does not go on as if nothing had happened: it stays closed until it knows who has left it since.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| WORD-1 | A city says every hour how far it is: its life, the number of its last change, a sum, and a number of the word that is one higher each time, over all its lives. It writes the word down before it sends it and sends the same one until it hears yes; the same word is always the same yes. Another word under a number we have, a lower number, or an earlier change of the same life, or another sum at the same change, is `set-back`, and changes nothing here. A number more than a million ahead is a mistake: `bad-request` | faults `anotherWordIsFine`, `earlierChangeIsFine`, `anyNumberIsFine` | `Words.OnlyForward` |
| WORD-2 | Whoever hears `set-back` stays closed, gives itself a new life and asks `trips/know`. The answer also holds its last word: what is later than that change we do not know either. The older life is `old-life` from then on. Both refusals end the word that waits; the next one has the number after the last we have. A healthy city never hears `set-back`, whatever is lost or comes late | fault `oldLifeSaysAWord` | `Words.AfterItWasPutBack`, `Trips.Storm` |
| WORD-3 | The word stands in the journal before the yes: else after a restore of ours the older disk would be believed | faults `wordNotLogged`, `replayGoesBack` | `WordsAlone.WeWerePutBack` |
| WORD-4 | When a city speaks: once an hour; at every start before it opens, the word on its disk once more, and then `trips/work`; and a new word after each departure that got a yes, before it says `done`. So a copy from before a departure is noticed at the start: either the new word is here, and the old one is `set-back`; or `done` was never said, and `trips/work` names a call that the city does not know (`Calls`), also one that nobody has decided yet. So a city asks one `trips/work` after the other, and forgets the number of a call only after its `done` got a yes, when it sends the next one. The same holds for each later `trips/work`: a letter from before the copy may come late. Calls of an older life, or from before a restore of ours, are not named. **What nobody notices:** a copy that is younger than the last word and than the last departure; nothing of it has reached anybody else. Nor a copy from before a departure that got no new word yet, if we ourselves were put back in between; and a letter from before the copy that reaches us after the start is noticed only with the next `trips/work`, some seconds later. New words are at least 10 seconds apart (`slow-down`), for each is a line in the journal | faults `aLineEachSecond`, `openCallsNotNamed`, `olderLifeAccuses`, `restoreAccuses` | `WordsAlone.NotTooOften`, `Words.PutBackAfterADeparture`, `TripsAlone.StormWithRestore` |

### PLAY: who plays where
| Line | What must be true | Paper | Test |
|---|---|---|---|
| PLAY-1 | That somebody is in a city says his own PC, with the pass it went in with, in the rhythm we name (300 seconds): a city could make visits up. Only his own pass counts, only one of ours, and not after its end. Nothing of it is kept yet, because nobody reads it | faults `anybodysPass`, `oldPassPlays` | `Words.HisOwnPcSaysIt` |

### SEAT: a second player at one PC, with his own account
Class usual, but its paper opens a door: the lines SEAT-3 and 4 as the pass. `src/Door/Seats`.
**For the player:** the screen shows a code; he types it where he is logged in himself, sees which city it is and says yes; he sits. He never logs in at the PC of somebody else. **Not here:** who sits at the PC and until when (the city), the key of his card (a seat pass never changes it).

| Line | What must be true | Paper | Test |
|---|---|---|---|
| SEAT-1 | A logged-in player's PC shows a code: `XX-XX-NN` without 0, O, 1 and I, good for 5 minutes. The PC asks every 2 seconds whether somebody confirmed it. The first who does has it; for everybody else, and after its time, it is `no-such-code`. A new code of the same PC ends the open one. Who shows it cannot confirm it. A code may be lost by a crash of ours, and always is by a restore: then a new one is shown | faults `everybodyConfirms`, `codeForEver`, `twoCodesOfOnePc`, `oldCodeCounts` | `Seats.ShownConfirmedAndIn`, `Seats.FirstOneCounts`, `SeatsAlone.AfterARestore` |
| SEAT-2 | After 5 wrong codes of one account within 10 minutes he hears `too-many`, also for the right one, and also when he sends them all at once | faults `wrongNotCounted`, `wrongAtOnce` | `Seats.WrongCodes` |
| SEAT-3 | The seat pass is a text of a kind of its own with a key of its own. It names the city, his number there, the key the PC made for it, the mark of the PC and the city's life, and holds 12 hours. With another PC or key it is `pass-not-holder`; in another life of the city `seat-pass-over`. It is never good as a pass, nor a pass as a seat pass | faults `anyPc`, `seatNoProof`, `anyLife` | `Seats.OnlyForThisPlace` |
| SEAT-4 | Its number rises for the person and is good for one coming-in; while his sitting stands, the same number lets him in once more. A lower number than the highest used is `seat-pass-over`. The city keeps the highest on its disk, for each key of ours: a withdrawn key takes its numbers along, not those of the others | faults `goodTwice`, `sameNumberTwice`, `deadKeysNumberStays`, `deadKeyFreesAll` | `Seats.NumbersRise`, `Seats.ShownConfirmedAndIn`, `SeatsAlone.AfterARestore` |
| SEAT-5 | Banned, leaving or gone counts for it as for a pass: no paper is made any more, and one that is made does not open the city. His number in the city stands in the journal before the paper is given out, and our life in the upper half of the seat pass number: after a restore an older paper is `seat-pass-over`, for his number may be forgotten. Deleted, nothing of him stays | faults `paperForTheBanned`, `seatOfAnOldLife`, `paperBeforeTheJournal` | `Seats.BannedOrGone`, `SeatsAlone.AfterARestore` |

### END: we are no more
Class dangerous: a false word would cut every city off for ever. `src/Contract/Ended.cs`, the end of the trips in `src/Door/Travel`.
**For the player:** the cities play on without us, whoever is away in another city is home two hours after his home has heard the word.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| END-1 | Only a signed word of the kind `ended` says that we are no more; silence never does. It is for everybody and names the time before which the last permission was given | | `Signs.EndedNeedsTwo` |
| END-2 | It counts when both roots have signed the very same words, as two texts, in whatever order and however far apart. One alone is `two-keys-needed`, and is kept. Once taken it stays | faults `oneRootEnds`, `notTheSameWords` | `Signs.EndedNeedsTwo` |
| END-3 | Is one root lost: the other one together with a successor, whose key (kind `ended`) stood in our list when we were last heard, and not before 90 days after that, by our time and by the clock there: `not-yet`. An old answer that comes late does not count as heard. Name and key are kept from that time: a list from the silence adds nobody, changes no key and drops nobody, only withdraws. So one stolen root names no successor of its own | faults `successorAtOnce`, `successorFromTheSilence`, `successorByName`, `lateAnswerCounts` | `Signs.EndedNeedsTwo` |
| END-4 | First staff end the permissions, for good and with the name of the world written out (`staff/end`); from then on `trips/permission` says `service-ended`, a departure, also one that is still open, is a no with this reason, and what brings people home still works. The act waits for every permission that is being given, says the time, and stands in the journal. Then the roots sign that time on a machine of their own, the texts go into the folder of the keys as `ended.jws`, and only if the time is the right one do `keys` and `alive` tell it. A word that lies there before staff have ended anything ends nothing, unless our journal was lost. As long as the folder cannot be read, trips are not opened again | faults `permissionAfterTheEnd`, `toldTooEarly`, `wordEndsUs`, `clockBeforeTheWait`, `reopenedAfterTheEnd`, `openedBeforeWeLooked`, `endNotLogged` | `TripsAlone.WeEnd` |

## 4. Requests

Everything is `POST` with JSON under `/v1/`. Two exceptions: what only reads is `GET` (`servers`, `keys`, `well`, `live`, `ready`, `news`), and `token` is a form in the usual OAuth language (grant types `urn:game:ticket`, `urn:game:test`, `refresh_token`), because OpenIddict speaks it. Words are only added. Numbers and ids are text. Each may be sent twice.

| Request | Who may | Refusals besides `bad-request`, `slow-down`, `try-again`, `shut`, `other-words` (update the program; nothing is decided) |
|---|---|---|
| `challenge` | anybody | |
| `token` (Store ticket, test login, refresh) | anybody | `ticket-bad`, `ticket-old`, `ticket-used`, `wrong-game`, `banned`, `session-over` |
| `me`, `logout`, `logout-all` | player | `session-over`, `banned` |
| `me/delete` | player | `session-over`, `banned`, `owns-community`, `has-coins`, `journal-away` |
| `me/stay` | player | `session-over`, `banned`, `no-such-deletion`, `journal-away` |
| `deletion` | anybody who knows the number | `no-such-deletion`, `being-settled` |
| `purse`, `purse/wares` | player | `sales-shut` |
| `purse/buy` | player | `sales-shut`, `price-changed`, `no-such-ware`, `purse-full`, `too-many`, `shop-away`, `journal-away` |
| `purse/finish`, `purse/give-back` | player | `no-such-order`, `not-paid`, `frozen`, `too-late`, `shop-away`, `journal-away` |
| `purse/spend` | player | `price-changed`, `no-such-ware`, `not-enough`, `journal-away` |
| `communities/register` | player | `too-many`, `bad-name`, `bad-key`, `journal-away` |
| `communities/new-key` (with a request number), `communities/close` | the owner | `not-yours`, `bad-key`, `journal-away` |
| `pass` | player | `no-such-community`, `key-used-elsewhere`, `bad-key` |
| `seat/code` | player | `no-such-community`, `bad-key` |
| `seat/look`, `seat/confirm` | player | `no-such-code`, `too-many`, `no-such-community`, `journal-away` |
| `seat/pass` | the player who asked for the code | `no-such-code`, `journal-away` |
| `alive` | server | `bad-key` |
| `news?after=N&ask=<random word>` | server | `bad-key` |
| `trips/permission` after our end | server | `service-ended` |
| `staff/bulk`, `staff/place` | staff | `broken-text`, `wrong-key` (bulk), `no-such-community` (place), `journal-away` |
| `looks` | player | `session-over`, `banned`, `being-settled`, `not-yours` (get a pass first) |
| `playing` | player | `session-over`, `banned`, `being-settled`, `pass-bad`, `pass-old`, `pass-key-unknown`, `not-yours` |
| `trips/leave`, `trips/reserve`, `trips/return`, `trips/work`, `trips/done`, `trips/permission`, `trips/know`, `trips/know-part`, `word` | server | `bad-key`, `old-life`, `set-back` (word), `trips-shut`, `no-such-call`, `older-life-runs`, `no-such-revision`, `journal-away` |
| `trips/home`, `trips/where` | player | `session-over`, `banned`, `trips-shut`, `journal-away` |
| `staff/trips/open` | staff port with staff key | `too-early`, `journal-away` |
| `staff/end` | staff port with staff key | `journal-away` |
| `servers`, `keys`, `well`, `live`, `ready` | anybody | |
| `staff/ban`, `staff/unban`, `staff/delete`, `staff/stay` | staff port with staff key | `no-such-account`, `no-such-deletion`, `journal-away` |
| at the till: `staff/till`, `staff/till/gift`, `staff/till/give-back`, `staff/till/release`, `staff/till/let`, `staff/till/sales` | staff port of the till with its own staff key | `no-such-order`, `purse-full`, `frozen`, `amount-changed`, `shop-away`, `journal-away` |

A banned player cannot delete himself (`banned`); he writes to us and staff do it.

**Checked by the server itself, without us:** `pass-bad`, `pass-old`, `pass-early`, `pass-other-server`, `pass-key-unknown`, `pass-key-withdrawn`, `pass-not-holder`, `pass-renew`, `seat-pass-over`, `banned`, `gone`, `being-settled`. By whoever opens a signed text: `too-large`, `broken-text`, `unknown-kind`, `wrong-key`, `other-city`, `not-newer`, `orders-missing`, `two-keys-needed`, `not-yet`. `too-old` is kept for a call older than we keep answers: final, never "update".

**Locks, always in this order:** account, then communities by number, then travellers. Two acts can wait for each other, never for ever.

## 5. What goes wrong (STPA) and who attacks (STRIDE)

| Goes wrong | Why a sensible person or program does it | Line |
|---|---|---|
| Ban lands while a login or a pass is under way | both read "not banned" first | DOOR-6, 7, PASS-6 |
| Answer lost, player asks again, is taken for a thief | mobile network | DOOR-4 |
| News number 8 is written before 7, the server asks "after 8" | a counter of the database is handed out before the commit | COMM-7 |
| Yesterday's copy goes live | an outage, an owner in a hurry | SHELL-4, 5, 13, 14, DOOR-11, PASS-10, DEL-5 |
| Journal is full or away while banning | another machine | SHELL-2 |
| A city is put back from a copy while the older one still runs somewhere | an owner moves to another machine | TRIP-9 |
| We forget whom we allowed to be played where | our own restore, a long break, a clock that jumps | TRIP-10 |
| A server's clock is wrong by a year | empty battery | PASS-8 |
| Store is down | happens | DOOR-3, 4 |

| Attack | Answer |
|---|---|
| **S**poofing: ticket of another game, copied ticket, copied pass, false server | DOOR-2, PASS-2, 4, COMM-3, KEY-5 |
| **T**ampering: changed pass, "alg none", another key, a list of ours that is not from us | PASS-3, KEY-1, 2 |
| **R**epudiation: "I never banned him" | BAN-2, SHELL-2 |
| **I**nformation: two owners compare lists; stolen database; tokens in traces | PASS-1, 5, DOOR-8, SHELL-11 |
| **D**enial: flood at the login, 200 communities, a list that costs | cheap checks first, COMM-1, 6, limits per address |
| **E**levation: player calls a server request, server calls staff, somebody else's row | BAN-3, section 4 as a table in the code, tested cell by cell |

## 6. Bad days, as examples

| Before | What happens | After |
|---|---|---|
| Kim is in, his refresh answer is lost | he sends the same token 5 seconds later | he is in, one session |
| a thief copied Kim's token yesterday | Kim refreshed since; the thief tries | both are out, Kim logs in again |
| Kim is banned at 12:00:00.000 | his login began at 11:59:59.990 | the token he gets is dead at its first use |
| Kim is banned for one day | the day is over, nobody does anything | his cities let him in again |
| the backend is dead since Monday 9:00, pass from Monday 8:00 | he joins on Thursday 7:59, then 8:01 | yes, then `pass-old` |
| Kim deleted himself at noon, copy from 11:00 is put back | the program starts | shut; after the replay Kim is gone and his cities hear `gone` again |
| the program is killed after the commit of a ban, before the journal | the other copy writes the line within a second | the ban counts, staff ask again and hear yes |
| two owners lay their lists side by side | same player | different numbers, different keys |

## 7. Smallest version and what stays out
Built: all lines above. **Not built:** the real store ticket (the stand-in has the same form), staff logins, handing a community over, asking a server whether it answers, provisional numbers adopted after an outage, a second place for the journal (**now a folder on the same machine: whoever loses the machine loses the bans since the last copy**; must move before the first real player), export of one's data.

## 8. Assumed, not decided
15 minutes, 30 days, 60 seconds, 5 minutes, 72 hours (given), 30 and 90 seconds, 3 communities, list every 5 seconds, 5 minutes of clock difference.
**Known gap:** accounts made after the last copy are lost with it (a minute at a good host), unless he paid, travelled or owns a community; such a player gets a new number. His key for that community is still the same, so the city can give him his house back later. Not built.
**Price of deletion:** a city that had banned somebody by itself does not recognise him after he deleted himself at us and came back.
**Why not "used once":** with 72 hours without us he could join once only. So the pass is bound to a key of the player and every joining signs a fresh number (PASS-4).
