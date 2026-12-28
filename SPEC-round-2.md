# Slice 2, second round: the till becomes a shop (last form after the review, 24 December 2026)

**Read by three reviewers, each alone; what they found is worked in.** A line moves into `SPEC.md` in the commit that builds it, and is struck here ("built"). When none is left this file goes. (It stands apart because the build demands that every test named in `SPEC.md` exists.)

**Where we stand.** Slice 2 already runs as a rough draft: orders, lots, things, giving back, bank paybacks, staff, restore, a pretend shop (`SPEC.md`, TILL-1 to 14, LOOKS-1, 2). This paper is the difference: what changes, what is new. Every line of TILL that is not named here stays as it is.

**For the player:** he buys as many coins as he wants, in his own currency. He sees what is bought, found and given. He can buy something together with friends. What he gives back is gone everywhere within a minute, and nothing of his is lost when we, the shop or a city fall over.

**Not here:** the real the store (needs the game's number and key), game money of any kind, trade, gifts from player to player, chance, subscriptions, a second shop, staff logins with names.

## 1. Words

- *Purse*: all lots of one account. It has no sum of its own; the sum is always counted from the lots.
- *Lot*: coins that came in together, with one **origin**: `bought`, `found` or `gift`.
- *Order*: one order at the shop. It has one line, one amount, one currency, and makes one lot.
- *Spending*: one thing taken for coins, with the parts of the lots that paid for it.
- *Common order*: several people pay for the same thing, each for himself (section 5).
- *Change*: a line that says "this account's looks were taken back in part or whole" (section 7).
- *Wish*: he asks us to give an order back.
- *Looks number*: counts for one account how often something was taken from it. It only rises, lies in the journal line of the act that took, and is the same again after a restore.

## 2. Who owns which fact

One writer per fact. Everybody else asks or gets a copy with a number.

| Fact | Owner | Others get it by |
|---|---|---|
| Money was taken or went back | **the shop** (the store, here the stand-in) | our question and its report; never by the player's word |
| Order, lot, spending, common order, price table | **Till** | the door asks for one account |
| Country, currency and standing of a buyer | **the shop** | Till asks before each order and writes down what it used |
| Who somebody is, which cities know him | **Door** (Accounts, Communities) | Till sees only the account number |
| He was here on this day | **Door** (it gave him a pass) | Door tells Till with a number made from account and day |
| What he may wear in this city | **Till**, signed by the Door (LOOKS) | statement, fetched by his own PC |
| "Older statements no longer count" | **Door**, as news of the community | the city reads its news (COMM-7) |
| Game money, purses and crew money in a city | **the city** (Money module) | nobody. We neither store nor see it |

**Shared money, as read here:** a crew's purse of game money belongs to the city, so it is not in this slice. A shared purse of paid coins would pass value from player to player, which ADR-0042 forbids. What stays is buying together.

## 3. Purse and lots

| Line | What must be true | Paper | Test to write |
|---|---|---|---|
| TILL-11 | built, see `SPEC.md` | | |
| TILL-21 | built, see `SPEC.md` | | |
| TILL-22 | A thing has two switches: *shown* and *for sale*. Taking a thing out of the sale takes it from nobody who has it. A thing without a price cannot be bought. A thing nobody knows is never skipped in silence: it goes to staff | | `TillWares.ShownButNotSold`, `TillWares.NoPriceNoSale` |

## 4. Buying through the stand-in, in the store's form

The stand-in gets the form of the store's order calls: begin, charge, ask, pay back, report, and "who is this buyer". It keeps its bad days and gets new ones: a short page, a locked buyer, another currency, a payback by the bank or for fraud. It shares no code with our books.

| Line | What must be true | Paper | Test to write |
|---|---|---|---|
| TILL-15 | built, see `SPEC.md` | | |
| TILL-16 | built, see `SPEC.md` | | |
| TILL-17 | We know every word the shop can say, and each leads to one act (table below). **Why** money went back is kept and shown to staff: he asked, support, bank, fraud. After bank or fraud this account cannot buy until a person has looked, and the lock stands at once, also when the flood of TILL-10 holds the payback itself; it lies in the journal. What he has and has paid for stays his | fault `fraudBuysOn` | `TillWords.EachWordOneAct`, `TillWords.AfterFraudAPersonLooks` |
| TILL-19 | built, see `SPEC.md` | | |
| TILL-24 | built, see `SPEC.md` | | |

| The shop says | We do |
|---|---|
| begun, he has not agreed | wait, ask again; after a day the order ends |
| agreed, not charged | charge only if the order is younger than a day, nothing is shut for it and the account is not locked; then ask what is true. Else it waits, and ends after a day |
| charged | one lot, once |
| failed | the order ends; if "charged" comes later all the same, it counts (over the limit: TILL-11) |
| paid back whole (he asked, or support) | TILL-5: the lot goes, what it paid for ends |
| paid back by the bank, or for fraud | the same, and TILL-17 |
| paid back in part | freeze, a person looks (TILL-10). Our orders have one line, so this should not happen |
| an order we do not know, or a sum that does not fit | book nothing, free nothing, a person looks (TILL-4) |

## 5. Buying together (SHARE)

Built, see `SPEC.md`.

## 6. Giving back

TILL-5, 7, 8 and 10 stay. New:

| Line | What must be true | Paper | Test to write |
|---|---|---|---|
| TILL-18 *(waits)* | **Not built before the store's own page or the first real app shows that it asks a game of our kind.** the store asks **us** whether an order may be refunded, when the player writes to its support. The till has no open port, so the door answers after asking the till. It only reads. Paid and not gone: yes. Gone: no. Till away or order unknown: an error, **never "no"** and never "yes". It gives an answer only to the shop's own key; that key and the player's the store number are never written to a log | fault `awayMeansNo` | `RefundQuestion.OnlyReads`, `RefundQuestion.AwayIsNoAnswer`, `RefundQuestion.KeyIsNotLogged` |

## 7. News to the cities (OUT)

**Why:** a statement of looks counts 30 days (LOOKS-1). Today a city never hears that a look was taken back.

**The way:** the till writes a *change* in the same act that takes something back. A change names the account and its new looks number. The door fetches changes by number, and writes for each city that knows this person one piece of news, `looks-changed`. Each statement carries the looks number too, read in the same moment as the things. The city drops a statement with a lower one; his PC fetches a new one. Only taking back makes a change. What is new, his PC shows by itself with the next statement.

| Line | What must be true | Paper | Test to write |
|---|---|---|---|
| OUT-1 | The change is written in the same transaction as the payback or the end of a common order. There is no taking back without it, and none without a taking back | `out.qnt` NoneMissing, fault `afterTheCommit` | `Out.SameActOrNone` |
| OUT-2 | It leaves the till only when its journal line is written, and never past one that is not (as COMM-10) | `out.qnt` OnlyWritten, fault `beforeJournal` | `Out.WaitsForTheJournal` |
| OUT-3 | "Everything after N" skips nothing, also when two are written at once. After a restore the numbers go on above every number ever given, and what is played from the journal is told again | `out.qnt` NothingSkipped, faults `counterBeforeCommit`, `sameLife` | `Out.TwoAtOnce`, `Out.AfterARestore` |
| OUT-4 | The door moves its mark in the same act in which it writes the news. Killed in between, it reads the same change again; twice the same change leaves the city with the same result | `out.qnt` NothingSkipped, fault `markFirst` | `Out.KilledBetweenReadAndWrite` |
| OUT-5 | The news holds: person number in this city, and the looks number below which his statements no longer count, moved by a secret of its own for each city and person. **No thing, no price, no amount, no reason, and there is no field for it; of the time only the day** (BACKEND-LINK-6). Two cities cannot find out from it that they know the same person | by hand; faults `sameNumberEverywhere`, `tellsTheSecond` | `Out.TellsNothingElse` |
| OUT-6 | **No clock decides it.** Things and looks number come from the till in one look at its books, and the number rises in the act that takes something. So a statement made after the change always carries at least the number the news names, one made before always a lower one, however late either comes. The city keeps the highest number it was told, and takes no lower one. A city that does not say it knows `looks-changed` gets no statement with bought things | `out.qnt` GoodOnesLive, TwiceIsOnce, faults `cityForgets`, `tellsTheDeaf`, `clockOfTheDoor`, `numberFirstThingsLater` | `Out.LateNewsAndNewStatement`, `Out.CityThatDoesNotKnow` |
| OUT-7 | Every city that knows him gets it, also one that learns of him in the same moment, and one he is not in now. A city that was away reads it later. A deleted person makes no news; his changes are skipped with their number taken | fault `newCityHearsNothing` | `Out.CityLearnsHimMeanwhile`, `Out.DeletedMeanwhile` |
| OUT-8 | From the payback booked in our books until every city that can be reached can read it: under 60 seconds when all of ours is up. Paybacks that TILL-10 holds count from the moment a person lets them. If the oldest change nobody fetched is older than ten minutes, staff see it | faults `asksTooRarely`, `nobodySeesIt` | `Out.WithinAMinute`, `Out.OldestIsShown` |

**Before the first paid thing counts in a city:** the city must say that it knows `looks-changed`; until then no statement for it names bought things. The list of news is closed, so this kind is a new line of the contract (BACKEND-LINK-7).

**The honest price:** if the door falls over between the news and his next statement, he stands there without any paid look until it is back. The other way round would let a refunded look live for up to 30 days.

## 7a. Next parcel: the outside list (LIST), not built

**Why:** the rule of the save system changed on 25 December (the game's plan `spec/stage-2/saving.md` G-160, `spec/stage-4b/gaps.md` G4-67, model `outside.qnt`). Each city keeps one list of what came from outside: `asked`, `locked`, `taken_back`, `deletion_cancelled`, `gone`, `ban`, `ban_ends`, `life`, `applied`, `spoke`. Until our first word a stand-in in the city answers; after `spoke` only we do. So we must know what it already answered, else somebody is locked twice, or erased though he took it back.

| Line | What must be true | Paper | Test to write |
|---|---|---|---|
| LIST-1 | We keep a copy of the whole list of each community, entry by entry as it stands, with number and sum; people only by their number in that community. The city sends what is new behind the end we name. The same part twice is the same copy; a part that does not go on from our end changes nothing | `list.qnt`, faults `holeInTheCopy`, `partTwice` | `List.CopyIsTheList`, `List.SamePartTwice` |
| LIST-2 | An entry is in our journal before we say yes to it. After our own restore we ask from the end we still have; until then we order nothing | fault `yesBeforeJournal` | `List.AfterOurRestore` |
| LIST-3 | We answer whatever has no end there, and only that: `asked` without `gone` or `deletion_cancelled`, also when the stand-in had locked already (no second `locked`, and no `gone` before its `until`); `taken_back` without `deletion_cancelled`. What has an end gets no second one | faults `locksTwice`, `goneTooEarly`, `endsTwice` | `List.AnswersWhatIsOpen`, `List.StandInHadLocked` |
| LIST-4 | A word is person, sort, life, change and date (`on` = the `wished` of his account). Never its number, never life and change alone: a folder put back gives those again | fault `knownByNumber` | `List.SameNumberOtherDay` |
| LIST-5 | Our orders carry a series of their own. It may jump, never falls, also after a restore; each order names the one before (`after`) and the end of the list (number and sum) it was given for | faults `orderWithoutBefore`, `seriesFalls` | `List.OrdersMayJump` |
| LIST-6 | We order only for a city whose list goes on from our copy, for one life at a time, and nothing before its first word. That word comes only when `spoke` is on its disk and `applied` covers it | faults `ordersOnAnOldList`, `twoLives`, `ordersBeforeSpoke` | `List.NothingBeforeSpoke`, `List.OneLifeSpeaks` |
| LIST-7 | If the two lists differ, our copy counts. It goes to the city whole, in parts of one moment with a sum (as TRIP-12), and only as the answer to its newest question | fault `answersAnOldQuestion` | `List.CopyComesBack` |
| LIST-8 | We say plainly whether we know a community at all. "Not known" is never said while we are unsure (away, or after our restore): on that word the stand-in erases | fault `unsureIsUnknown` | `List.KnownOrNot` |

**Promises in `SPEC.md` that must follow:**
- DEL-1, DEL-8: a wish can also begin in the city, before our first word. Its days then count from the `locked` of the list, and `gone` carries that `until`. "We alone count the days" holds from `spoke` on.
- DEL-7: one wish of an account can be several `asked` in several lists; `me/stay` ends each with one `deletion_cancelled`, and a wish the city knew first gets a number from us once.
- DEL-9: the signed file is one of our orders too, so it names `after` and the end of the list.
- COMM-7, 8, 10: news about persons (locked, cancelled, gone, banned, ban over) become orders in the series of LIST-5. Numbers may jump there already; new are `after` and the end of the list.
- PASS-7: `ban` and `ban_ends` go the same way; what the stand-in had banned stays banned.
- TRIP-9, WORD-1, 2: a city that was put back gives itself a new life; only that one may speak for the list, and its answer to `trips/know` says as well whether its list goes on from our copy.
- BULK stays as it is: no person in it. The till and OUT stay as they are: the list holds no money and no thing, and `looks-changed` is no word of the list.

**Before it is built:** the contract of stage 4b (`WishOut` as entries with number and sum, `vectors/orders.tsv` with `after`) must be changed there first; then `list.qnt` here beside `outside.qnt`; then the tests, red first, with `vectors/two-lists.tsv`.
**Open:** we lose our own copy and the journal with it (BACKEND-LINK-15): then nobody knows which list is right. Not decided here.

## 8. Requests

Each one carries a request number made by the caller. The same number with the same content gives the same answer for ever; with other content `bad-request`. Reading needs none.

| Request | From | Changes | New refusals |
|---|---|---|---|
| `purse` *(more)* | player | nothing: lots with origin, "give back until", waiting list | |
| `purse/buy` *(more)* | player | order | `look-first` |
| `purse/finish`, `purse/spend` | player | as today | |
| `purse/share/open`, `/join`, `/leave`, `/close` | player | common order | `too-fresh`, `not-invited`, `share-over`, `closed-here` |
| `shop/refund-allowed` | the shop, at the door | nothing | an error with a text, in the shop's form |
| `till/changes?after=N` | door | nothing | `journal-away` |
| `staff/till/account-open` | staff | one line | |

**Bugs of others, each a case for our tests:** a negative number that becomes a gift (`TillSpend.NegativeIsRefused`); amounts over 32 bits (`TillTrouble.SumsNeverWrap`, exists); a retry that keeps old values, and two changes of one purse at once (`TillSpend.TwoHundredAtOnceSpendWhatIsThere`, exists); a refund for somebody who was deleted (`TillBack.DeletedMeanwhile`); one receipt number twice in one report (`TillReport.SameOrderTwiceOnAPage`).

## 9. Bad days, told

1. He buys 700 coins, has 100 found, and takes a paint for 300. Found 100 and bought 200 pay. The bank takes the money back. The lot goes, the paint ends, the 100 found coins are his again. Within a minute his city takes the paint off.
2. We fall over while the common order of three ends. After the start either all three shares are back or none, and then the shop's report ends it again.
3. The till is put back from yesterday's copy. The journal is played, the report is read until nothing new comes, then the sales open. The door hears some changes twice, with the same looks numbers; the city drops a statement that was already dropped.
4. The shop's report brings 200 rows although 500 were asked and 900 exist. We read on.
5. the store's support asks about an order while the till is away. The door says "error, ask again", not "not refundable".

## 10. Numbers assumed

| Number | Value | From |
|---|---|---|
| Limit of a purse | 50,000 coins = 500 dollars | ADR-0042 |
| Smallest and largest order | 100 and 10,000 coins | guess |
| Give back by himself | 14 days | EU rule, today's setting |
| Fresh coins | 72 hours | the store's advice |
| Common order | 7 days, 8 people | guess |
| Found coins | 1 lot a day, 300 coins a month | guess |
| Report | every minute, an hour of overlap; every hour, 7 days | today's setting |

## 11. How it will be proven

- Models first: `till.qnt` changed, `share.qnt`, `out.qnt` and `share.als` new. Each planted fault named above must be caught by the model or a test.
- Tests against the running programs with the stand-in on its bad days, two copies of the till, killed at any moment. Restore from the journal alone after each new kind of line: price table number, found, share, end of a common order, change.
- Order of work, each part useful alone. First what runs wrongly today: TILL-15, the order of paying in TILL-6, OUT. Then (1) TILL-16, 17, 19, 22, 24; (2) TILL-11, 20, 21; (3) TILL-25; (4) SHARE, last, and it can be left out without touching the rest. TILL-18 waits.

## 12. The seven questions, decided

Each is an agent default that the owner may overrule; number in `DECISIONS.md`.

1. **Buying together** stays: each pays an even share with his own coins, for his own right to the thing (69, 70).
2. **No seal** on bought looks. After three things given back in 90 days a person looks (71).
3. **`looks-changed`** is a new kind of news, and a city must know it before bought things count there (72).
4. **After bank or fraud** he cannot buy; his other lots stay free. One reviewer would freeze them too, because a stolen card may have paid several. Not taken: each of those comes back by itself through the bank, takes its things with it, and coins cannot leave an account. A person who looks can freeze them (73).
5. **A visit day** is a day on which we gave him a pass (74).
6. **Age:** left out (75).
7. **the store's refund question:** waits for proof (76).
