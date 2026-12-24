# Promises

Words: *account* = one person at us. *Community* = one owner's server. *Person number* = what one community calls one account. *Pass* = signed paper a player shows a server. *Shut* = the backend answers only "come back later".

## 3. Module by module

"Paper" = the model holds and its planted fault is caught. "Test" = a test against the running program, by its name in `tests/`; a name that does not exist fails the build (`Shape.SpecNamesRealTests`).

### SHELL: nothing we said yes to is forgotten
Class dangerous. **Not here:** backups themselves (hosting).

| Line | What must be true | Paper | Test |
|---|---|---|---|
| SHELL-1 | Yes is said after the commit, never before. What was answered survives a kill at any moment | `door.qnt` | `Kill1.*` to `Kill4.*` (25 kills each) |
| SHELL-2 | Ban, end of a ban, deletion, closed community, changed server key and withdrawn pass key are written to the **journal** too: a file at another place that only grows. The row for it is part of the transaction, the file follows. The asker hears "done" only when the file has it; until then `journal-away`: the act counts, but a restore could still forget it | `restore.qnt`, fault `yesBeforeJournal` | `Journal.*` |
| SHELL-3 | The journal holds only our numbers and keyed hashes, never a name or a store number | | `Journal.NoStoreNumber` |
| SHELL-4 | The program opens only when database and journal fit: no journal line the database does not know, no written row that is gone from the file, no beat in the file that is newer than the database's. It looks at the start and every second, and every request asks in its own transaction whether this is still the database that was looked at (its number, and when its PostgreSQL started). A journal with a line nobody can read is `journal-damaged`: shut until a person opens. A folder that is away for a moment is no lost journal. The two are first made by hand, once (`vo start` does it for the test place): no file = **shut** | `restore.qnt`, faults `opensAnyway`, `trustsEmptyFile` | `Restore.WholeStory`, `RestoreQuiet.ActsThatCommittedInTheOtherOrder`, `RestoreJournal.*`, `RestoreOld.OldCopyUnderARunningRequest`, `RestoreOld.JournalFolderAwayForAMoment` |
| SHELL-5 | Opening after a restore, in this order: write "life k" to the journal, k one higher than any there; then in one transaction take k, replay the journal, end all sessions; then open. Twice, or the same copy again, does no harm. If the journal itself is short or damaged, a person must say so by name; then k comes from the clock, because nobody knows how many lives there were. Pass keys made since the copy are found again in the key folder | `restore.qnt`, faults `forgetsToReplay`, `sameLife`, `lifeFromCopy`, `keepsSessions` | `Restore.*`, `RestoreOld.*` |
| SHELL-13 | Once a minute both sides are counted on by one (the beat), and both count the acts written, so an old copy is seen even when nobody was banned since. **Limit:** a copy younger than a minute, without any act of SHELL-2 since, passes for the real one: a logout of that minute is undone. While the journal cannot be written the beat stands still, and that minute lasts as long | `restore.qnt`, fault `noBeat` | `RestoreQuiet.QuietDay` |
| SHELL-14 | A journal row gets its number while the account (or community) is held. Replay goes by number, never by place in the file. The last word about a person is the last word after a restore | `restore.qnt` LastWordCounts, fault `fileOrder` | `Restore.WholeStory` |
| SHELL-15 | The journals can lie with the keeper, a small program on another machine. It can make a journal, add whole lines and read them out; it has no request that changes or removes one. Each journal has a key of its own: whoever holds the one of the door cannot write into the books of the till. A line that is no line of ours is refused, and one that stands there all the same is a damaged line, not a crash. "The keeper is away" and "its disk is away" never count as "the journal is lost" | | `Keeper.OnlyGrows`, `Keeper.AwayIsNotLost`, `Keeper.RestoreFromTheOtherMachine`, `Keeper.KilledInTheMiddle` |
| SHELL-6 | A torn or doubled line in the journal harms nobody: each line carries a checksum and its number. A line that nobody can read and that does not stand whole further down is damage, and opening says so (SHELL-5) | | `Journal.TornAndDoubledLines` |
| SHELL-7 | Time and random numbers are handed in. No rule asks the clock of the PC | | `Shape.NoClockInRules` |
| SHELL-8 | Two copies of the program run from the first day; nothing lasting lives in memory | | all tests use both copies |
| SHELL-9 | The program never changes the database's form; steps are files, run by a command, each once. Its database user cannot change or delete the journal rows | | `Shape.*` |
| SHELL-10 | It refuses to start with a missing, short or example key, and when nobody said whether this is the real place. In the real place there are no test logins | | `Start.*` |
| SHELL-11 | Every request leaves a trace from the call to the commit, without tokens, tickets or store numbers in it | | `Trace.*` |
| SHELL-12 | Every "no" has a name from the list in the contract. The database being away is `try-again` with seconds, never a naked error | | `Contract.*`, `Crash.DatabaseAway` |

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
| DOOR-11 | After a restore nobody is logged in; the next Store ticket lets him in again | `restore.qnt` ThiefStaysOut, fault `keepsSessions` | `Restore.WholeStory` |
| DOOR-10 | The test login and the stand-in for Store exist only where the program does not run for real | | `Start.*` |

### COMMUNITIES: whose server is this, and is it alive
Class normal.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| COMM-1 | A person registers a community and gets its number and, once, its key. At most 3 living ones per account, also when 200 requests come at once | `rights.als` | `Communities.AtMostThree*` |
| COMM-2 | The same request number twice makes one community. The second answer says so and shows no key; who lost it asks for a new one | | `Communities.SameRequest` |
| COMM-3 | Only the owner changes the key or closes it. The old key is dead at once, also for a question that is on its way. A change carries a request number: asked twice, it makes one key, and only the first answer shows it | `rights.als` | `Rights.CellByCell`, `Communities.NewKey*` |
| COMM-4 | A server reports every 30 seconds or as we tell it; 90 seconds silent and it leaves the list. Signs of life lie in one table without log that both copies of the program read; the lasting tables are never written | | `Later.SilentServerLeavesTheList` |
| COMM-5 | The address in the list is the one the report came from, only the port is told. So nobody can point players at a stranger's machine | | `Communities.AddressIsTheirs` |
| COMM-6 | The list is made ready every 5 seconds; asking for it costs the database nothing | | `Crash.DatabaseAway` |
| COMM-7 | **News** for a community (banned, ban over, gone) carry a number that only rises. "Everything after N" never skips one, also when two are written at once: the community's row is held from taking the number to the commit | `pass.qnt` NothingSkipped, fault `sequence` | `News.*`, `Pass.LateNews` |
| COMM-10 | News leave us only when their journal line is written, and never past one that is not. Else a restore gives the same number to other news, and the server never asks for it again (found by the model) | `restore.qnt` NewsGoOn, fault `newsBeforeJournal` | `Journal.AwaySaysSoAndNewsWait` |
| COMM-8 | After a restore the next news number is higher than any ever given | `restore.qnt`, faults `sameLife`, `lifeFromCopy` | `Restore.WholeStory` |
| COMM-9 | A community of a banned owner leaves the list, but it still gets its news | | `Bans.Owner` |

### PASS: into a city, also while we are away
Class dangerous. **For the player:** he joins for 72 hours although our backend is dead.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| PASS-1 | Each community knows a person by another number, fully random, for ever the same one there. The server never sees the account number or the store number | `rights.als` NoLink | `Pass.TwoCommunities`, `Pass.TwoHundredAtOnce` |
| PASS-2 | A pass names one community, one person number, one key of the player, start and end (72 hours). For another community it is worthless: `pass-other-server` | `pass.qnt`, fault `anyServer` | `Pass.*` |
| PASS-3 | The server checks it with no network: only ES256, never what the pass itself says; unknown or withdrawn key is no | | `Pass.Oracle` |
| PASS-4 | The player proves that he holds his key by signing a fresh random number of the server. A copied pass is worthless. He may show his own as often as he likes for 72 hours | `pass.qnt` OnlyTheHolder, fault `noProof` | `Pass.CopiedPass` |
| PASS-5 | The player's key is made for this community alone, so two owners cannot match people by it. One key for two communities is refused: `key-used-elsewhere`; also a key he has changed since | `rights.als` NoLink, fault | `Pass.KeyPerCommunity`, `Pass.NewKeyKeepsTheNumber` |
| PASS-6 | Whoever is banned or gone gets no pass, and every community that ever gave him a number hears of it, also when pass and ban come at the same moment | `pass.qnt` EverybodyHears, fault `noLock` | `Bans.PassDuringBan` |
| PASS-7 | A server that reads the news refuses him from then on; one that is cut off can be wrong for 72 hours at most. The news of a ban carries its end, and the server lifts it itself; "ban over" is only sent when staff lift it early | `pass.qnt` AtMost72 | `Bans.OldPass`, `Later.BanEndsByItself` |
| PASS-8 | A server's clock set back does not make old passes good: the latest time it ever knew, moved on by the time its program runs and saved, counts as the least. A clock that ran ahead is put right by the next news, and once we told the time no clock far ahead of it is believed. **Limit:** machine off, clock wrong and no contact with us, all three, is not caught | `pass.qnt`, fault `believesClock` | `Pass.Clock*` |
| PASS-10 | A pass names our life (the number of our restores). A server that has heard of a newer life wants a fresh pass: `pass-renew`. Else a player whose number we forgot in the restore could never be reached by a ban | `pass.qnt` EverybodyHears, fault `oldLife` | `Restore.WholeStory` |
| PASS-9 | Two pass keys are valid at once; a new one works without a restart of anything. The list of keys, withdrawn ones marked, comes with every answer to `news`; a withdrawn one is dead as soon as the server hears of it. An older or empty list never takes the place of a newer one | | `Keys.*`, `Pass.LateKeys` |

### BANS and DELETION
Class dangerous.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| BAN-1 | Ban, dead sessions, news to all his communities and the journal line are one transaction: all or nothing | `door.qnt`, `pass.qnt` | `Kill1.*` to `Kill4.*` |
| BAN-4 | Lifting a ban carries a number of its own: sent again late, it does not lift a ban made since. A ban too: sent again late it does not come back. The number of one act with another account is `bad-request` | | `Bans.Late*`, `Bans.UnbanOf*`, `Bans.BansOnOldAndNewNumberAtOnce` |
| BAN-5 | Of several bans on one login the one that ends last counts, for him and in the news; lifting one leaves the others | | `Bans.ShorterBanLeavesTheLonger`, `Later.BanOutlivesTheKeptNumber` |
| BAN-2 | Every ban has a reason, an end or "for good", and who did it. The player hears `banned` with the end and the number of the ban | | `Bans.Says` |
| BAN-3 | Only staff ban or delete somebody else, and only over a port that the internet does not reach, with a key of its own | `rights.als` | `Rights.CellByCell` |
| DEL-1 | "Delete me" removes account, logins, sessions and person numbers in one transaction; every community where he was hears `gone` with his number there, also when only a restore replays it | `door.qnt` | `Deletion.EverywhereAndInNoTable`, `RestoreOld.WhatTheCopyDoesNotKnow` |
| DEL-2 | Afterwards nothing in the database holds his store number or account number, except the journal rows, the keyed hash of DOOR-9, and the books of the till, which keep his account number (not his store number) as books must | | `Deletion.EverywhereAndInNoTable` |
| DEL-3 | Whoever owns a community closes it first: `owns-community` names them. When staff delete him, his communities are closed with him | | `Deletion.Owner` |
| DEL-4 | Deleting twice says yes twice. Coming back later is a new person with new numbers | | `Deletion.EverywhereAndInNoTable` |
| DEL-5 | A deleted person stays deleted after a restore | `restore.qnt` DeletedStaysOut | `Restore.WholeStory` |
| DEL-6 | Who still has coins, or an order that may be paid already, is asked first (`has-coins`); he has to say that he knows they go with him. While the till is away nobody is deleted by himself | | `TillDoor.CoinsDoNotVanishUnasked`, `TillDoorAlone.TillAway` |

### TILL: coins for money, things for coins
Class dangerous. A program of its own with a database user, keys and a journal of its own. Only the door and staff reach it. The shop that takes the money is a stand-in (`src/PretendShop`) with bad days on purpose; it shares no code with our books.
**For the player:** what he paid for he gets, once, also when the shop, the network or we fall over in between. **Not here:** a real shop, taxes, other currencies, handing coins to somebody else (never), paying coins out (never).

*Lot* = the coins of one order or one gift. *Spending* = a thing taken for coins, with the lots that paid for it.

| Line | What must be true | Paper | Test |
|---|---|---|---|
| TILL-1 | One order is credited once, whoever tells us and however often: his own asking, our question, the shop's report. The same request number is the same order | `till.qnt` LotsAreWhole, fault `countsTwice` | `TillBuy.CoinsOnceHoweverOftenHeAsks` |
| TILL-2 | Our row and the line in the journal stand before the shop hears of an order. So an order that was charged is always known to us, also after a restore | `till.qnt` NobodyPaysForNothing, fault `orderNotLogged` | `TillRestore.JournalAway`, `TillRestore.FromTheJournalAlone` |
| TILL-3 | What the shop answers to an order to do something counts for nothing: afterwards we ask what is true. No answer means: ask again later, never "it failed" | `till.qnt` (answers may be lost) | `TillTrouble.ShopHasBadDays` |
| TILL-4 | The shop's report is read again and again, by the shop's clock and with an overlap: it finds what no question of ours finds. An order we do not know, or sums that cannot be true, credits nothing, frees nothing, and goes to staff; an order still open ends as `failed`, and coins whose money seems to be back are frozen until the shop says something that fits and a person has judged every such word he was shown (a word judged once never comes back); the doubt lasts through a wish, a "no" and a restore, and also when it comes before the first credit. The wrong sum itself is not kept, so a real part that goes back later is still noticed. A line that cannot be booked hides none after it | | `TillBuy.ShopSaysSomethingElse`, `TillTrouble.BrokenLineHidesNothing`, `TillBack.BankTakesItBack`, `TillBack.DoubtStaysUntilJudged`, `TillRestore.DoubtComesBack` |
| TILL-5 | "Paid back" is the last word about an order. The rest of the lot goes, every thing it helped to pay ends whole, other lots get back what they had paid towards it. The old request does not take the thing a second time | `till.qnt` NothingForNothing, EndedStays, faults `othersLose`, `keepsTheThing` | `TillBack.UndoesTheWholeSpending`, `TillBack.BankTakesItBack` |
| TILL-6 | A thing is paid whole or not at all, oldest lot first, once per request, also when 200 requests come at once. He says how much it may cost at most; for money he says the price he saw | `till.qnt` LotsAreWhole | `TillSpend.TwoHundredAtOnceSpendWhatIsThere`, `TillSpend.SameRequestIsOneThing`, `TillBuy.PriceHeSaw` |
| TILL-7 | Giving back: the lot is frozen and the wish written, here and in the journal; then the shop is called. Silence = the same call later. Before each call we ask whether the money is gone already, so it is not asked for twice, and whether it is our sum. There is no second road for the money. A "no" of the shop frees the coins, and he cannot ask again; if a part went back before, a person looks. A payback in part does not end a wish. An answer with a piece missing is silence, never a "no" | `till.qnt` OnePayBack, FrozenIsFrozen, WishStays, faults `secondRoad`, `newNumber`, `spendsFrozen`, `wishNotLogged` | `TillTrouble.WishWaitsForTheShop`, `TillTrouble.ShopSaysNo`, `TillTrouble.NoAfterAPart`, `TillTrouble.PartDoesNotEndAWish`, `TillTrouble.BankWasFaster`, `TillTrouble.WrongSumIsNotPaidBack`, `TillBack.TwentyAskAtOnce` |
| TILL-8 | The journal holds every order, credit, spending with its lots and how much of each, wish, no and payback. After a restore the books are the same as before, worked out from the copy and the journal alone, and what the shop did meanwhile is asked for. A line that fits nothing goes to staff and holds up nobody | `till.qnt`, faults `yesBeforeLog`, `spendNotLogged`, `backNotLogged`, `forgetsRequests`, `opensAtOnce` | `TillRestore.FromTheJournalAlone` |
| TILL-9 | The books are checked every hour in one question: each lot = what is free + what living things took of it. The sales are open for 36 hours after a clean check and shut by themselves when none comes, or at once when one is not clean. After a restore nothing is sold before the shop's report was read to its end. What a person shut stays shut, also after a restore. While they are shut nobody is charged, also not for an order that is open (a call that is out in that very moment still counts) | | `TillTrouble.SalesNeedCleanBooks`, `TillTrouble.ShutTakesNoMoney`, `TillRestore.ShutStaysShutAndALineIsMissing` |
| TILL-10 | More than 20 paybacks in an hour that nobody here asked for: the rest is frozen until a person says so, however long that takes; it can never be freed by mistake, because that money is gone. A payback in part always goes to a person; he says how much he saw go back, the shop is asked once more, and if it is more by now he looks again (`amount-changed`). A word of the shop that does not fit our order frees nothing | | `TillTrouble.FloodOfPaybacks`, `TillBack.PartGoesToAPerson`, `TillBack.WordThatDoesNotFitFreesNothing` |
| TILL-11 | Coins and cents are whole numbers. A sum too large stops the act, in the program and in the database; nothing wraps around, nothing falls below zero. One purse has a limit (50,000 coins, with what is under way and with gifts) for what comes in; what comes back to him from a payback is never refused for it. An order given up after a day is not charged any more | | `TillTrouble.SumsNeverWrap`, `TillBuy.PurseHasALimit`, `TillTrouble.OldOrderIsNotCharged`, `TillSpend.Gift` |
| TILL-12 | Nobody hears yes before the journal has it. Killed at any moment, what was answered stays true | `till.qnt` PaidStays, ThingStays | `TillRestore.KilledInTheMiddle`, `TillRestore.JournalAway` |
| TILL-13 | The till believes only the door about who is asking, and only staff may give coins. Its database user sees nothing of the door, the door's nothing of the till. A community's server can do nothing here | `lots.als`, 5 faults | `TillSpend.OnlyDoorAndStaff`, `TillSpend.NobodyElsesOrder`, `TillSpend.Gift` |
| TILL-14 | The player asks the door, the door asks the till in his name. Who pays is written into the journal with the keyed hash of his login first: after a restore that forgets his account he gets the same number, and with it his coins | | `TillDoor.BuysAsHimself`, `TillDoorAlone.PayingKeepsTheNumber`, `TillDoorAlone.TillAway` |

| TILL-15 | Extra coins: while a campaign runs, each paid order brings a share of its pack on top, once. Days are days of UTC, a broken coin counts for the player. A voucher is used once, by whoever brings it first | | |

Refusals: `sales-shut`, `shop-away`, `price-changed`, `no-such-ware`, `purse-full`, `not-enough`, `no-such-order`, `not-paid`, `frozen`, `too-late`, `has-coins`, `too-many`, `journal-away`.

**Checked on 23 December 2026:** `till` 35,730 states and 13 planted faults, `lots` up to 4 of each and 6 steps and 5 planted faults, all caught. **What the models do not say:** more than two orders and two things, part paybacks, two copies of the program at once.
**Assumed of the shop:** asked twice to pay back the same order number, it pays once. To be shown with the real one.
**Assumed, not decided:** 14 days to give back, 5 orders under way, 20 paybacks an hour, 36 hours, 50,000 coins.

**Checked on 23 December 2026:** 3 Quint models (TLC, every state) and 1 Alloy model. The right design holds: `door` 1,228,002 states, `pass` 11,926,806, `restore` 2,640,927, `rights` up to 4 of each and 6 steps. 22 + 7 planted faults, all caught. Run: `models/run.sh all`, `models/run-alloy.sh`. **What the models do not say:** more than 2 requests at once in one login, more than 2 cities, more than 3 bans and deletions, anything about OpenIddict's own code or PostgreSQL's.

## 4. Requests

Everything is `POST` with JSON under `/v1/`. Two exceptions: what only reads is `GET` (`servers`, `keys`, `well`, `news`), and `token` is a form in the usual OAuth language (grant types `urn:game:ticket`, `urn:game:test`, `refresh_token`), because OpenIddict speaks it. Words are only added. Numbers and ids are text. Each may be sent twice.

| Request | Who may | Refusals besides `bad-request`, `slow-down`, `try-again`, `shut`, `too-old` |
|---|---|---|
| `challenge` | anybody | |
| `token` (Store ticket, test login, refresh) | anybody | `ticket-bad`, `ticket-old`, `ticket-used`, `wrong-game`, `banned`, `session-over` |
| `me`, `logout`, `logout-all` | player | `session-over`, `banned` |
| `me/delete` | player | `session-over`, `banned`, `owns-community`, `has-coins`, `journal-away` |
| `purse`, `purse/wares` | player | `sales-shut` |
| `purse/buy` | player | `sales-shut`, `price-changed`, `no-such-ware`, `purse-full`, `too-many`, `shop-away`, `journal-away` |
| `purse/finish`, `purse/give-back` | player | `no-such-order`, `not-paid`, `frozen`, `too-late`, `shop-away`, `journal-away` |
| `purse/spend` | player | `price-changed`, `no-such-ware`, `not-enough`, `journal-away` |
| `communities/register` | player | `too-many`, `bad-name` |
| `communities/new-key` (with a request number), `communities/close` | the owner | `not-yours`, `journal-away` |
| `pass` | player | `no-such-community`, `key-used-elsewhere`, `bad-key` |
| `alive` | server | `bad-key` |
| `news?after=N` | server | `bad-key` |
| `servers`, `keys`, `well` | anybody | |
| `staff/ban`, `staff/unban`, `staff/delete`, `staff/withdraw-key` | staff port with staff key | `no-such-account`, `journal-away` |
| at the till: `staff/till`, `staff/till/gift`, `staff/till/give-back`, `staff/till/release`, `staff/till/let`, `staff/till/sales` | staff port of the till with its own staff key | `no-such-order`, `purse-full`, `frozen`, `amount-changed`, `shop-away`, `journal-away` |

A banned player cannot delete himself (`banned`); he writes to us and staff do it.

**Checked by the server itself, without us:** `pass-bad`, `pass-old`, `pass-early`, `pass-other-server`, `pass-key-unknown`, `pass-key-withdrawn`, `pass-not-holder`, `pass-renew`, `banned`, `gone`.

**Locks, always in this order:** account, then communities by number. Two acts can wait for each other, never for ever.

## 5. What goes wrong (STPA) and who attacks (STRIDE)

| Goes wrong | Why a sensible person or program does it | Line |
|---|---|---|
| Ban lands while a login or a pass is under way | both read "not banned" first | DOOR-6, 7, PASS-6 |
| Answer lost, player asks again, is taken for a thief | mobile network | DOOR-4 |
| News number 8 is written before 7, the server asks "after 8" | a counter of the database is handed out before the commit | COMM-7 |
| Yesterday's copy goes live | an outage, an owner in a hurry | SHELL-4, 5, 13, 14, DOOR-11, PASS-10, DEL-5 |
| Journal is full or away while banning | another machine | SHELL-2 |
| A server's clock is wrong by a year | empty battery | PASS-8 |
| Store is down | happens | DOOR-3, 4 |

| Attack | Answer |
|---|---|
| **S**poofing: ticket of another game, copied ticket, copied pass, false server | DOOR-2, PASS-2, 4, COMM-3 |
| **T**ampering: changed pass, "alg none", another key | PASS-3 |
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
Built: all lines above. **Not built:** the real store ticket (the stand-in has the same form), staff logins, handing a community over, asking a server whether it answers, a root key that signs the pass keys, provisional numbers adopted after an outage, a second place for the journal (**now a folder on the same machine: whoever loses the machine loses the bans since the last copy**; must move before the first real player), export of one's data.

## 8. Assumed, not decided
15 minutes, 30 days, 60 seconds, 5 minutes, 72 hours (given), 30 and 90 seconds, 3 communities, list every 5 seconds, 5 minutes of clock difference.
**Known gap:** accounts and communities made after the last copy are lost with it (a minute at a good host); such a player gets a new number. His key for that community is still the same, so the city can give him his house back later. Not built.
**Price of deletion:** a city that had banned somebody by itself does not recognise him after he deleted himself at us and came back.
**Why not "used once":** with 72 hours without us he could join once only. So the pass is bound to a key of the player and every joining signs a fresh number (PASS-4).
