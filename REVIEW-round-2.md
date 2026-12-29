**Verdict — take the shop in pieces onto main.** It adds variable-price coin buying, better refunds, daily rewards, a purse inbox, city-wide removal of refunded purchases and shared purchases. The biggest dangers are breaking existing orders and restores, losing main’s protection against selling with stale reports, and deleting accounts that still have money.

I compared `origin/main` at `6bfc99c` with `origin/round-2-source` at `a6dc13b`. They have no common ancestor. Everything below is from a read-only source review. No files changed, builds run or tests executed. **Proven** means the code establishes the finding. **Suspected** means an execution or concurrency test is still needed.

**Reading the references.** `M` means main. Unmarked references mean round-2-source. `W` means `SPEC-with-round-2.md`, `Draft` means `SPEC-round-2.md`. `Books`, `Hearing`, `Reading`, `Share` and `Till/Program` are under `src/Till/`. `Purse` and `Requests` are under `src/Door/Front/`. All abbreviated C# filenames end in `.cs`.

**1. Proven problems, worst first**

**Critical — the price migration cannot upgrade a populated shop.** `db/015-price.sql:3,10–15` drops the pack table and order pack column, then adds three compulsory columns without values for old orders. Its own comment acknowledges the assumption of an empty shop. PostgreSQL will reject this on existing orders. Main commits each migration separately, so earlier steps may already have landed when this fails. M `src/Kit/Pg.cs:77–85`.

**Critical — an empty database alone does not make that migration safe.** Main journals orders with `Pack`, and journals payment and refund without currency, tax or charge time. The source expects a different record and replays it directly into the new required columns. There is no conversion. A restore from an old journal can therefore fail even after a successful fresh installation. M `Books:8–15`, source `Books:8–17,105–109`, `Reading:114,129–142`. Establish whether any real orders or old journals exist before choosing an empty-only migration. Otherwise preserve the old representation, add a compatible reader and backfill before removing it.

**Critical — the source reverses main’s 36-hour shop safety repair.** A clean accounting check can renew selling indefinitely although the shop stopped reporting. The source checks only `until`. Main takes the earlier of that deadline and the last completed report plus 36 hours. Compare `Reading:18–21`, `Till/Program:210–218` with M `Reading:14–19`, `SPEC.md:133`.

**Critical — copying main’s deadline calculation alone still leaves a hole.** Once `heard` has a value, the source updates it even when a report remains incomplete. A staff override can also populate it. Repeated incomplete readings could keep extending main’s deadline. Preserve a separate last-complete-report time and distinguish a deliberate override. Test an unresolved gap lasting more than 36 hours, both before and after a restore. `Till/Program:181–207`, `Books:233–239`, `tests/TillReportTests.cs:32–47`.

**Critical — the source removes protection against deleting somebody when the till address is missing.** `Purse:53–57` answers that nothing is owed when no till is configured. `Requests:118–127` then allows deletion. Main already fixed this with a database question that works after a restore, even when the player agreed to surrender coins. M `db/012-till-used.sql:1–4`, `src/Door/Door/Accounts.cs:149–150`, `Requests:125–127`. Keep that check independently of the new visit check.

**High — shared purchases create another way to lose coins during deletion.** Two players spend their last 150 coins each on a 300-coin hat. The completed purchase leaves neither free nor held coins, so one player can request deletion without accepting a coin loss. During the seven-day wait the other gets a refund. The first player receives 150 coins back, but final deletion never asks again. `Purse:52–57`, `Requests:117–127`, `Share:137–141,152–158`, `src/Door/Deletion/Forgetting.cs:42–47,61–70,110–118`, `src/Door/Door/Accounts.cs:219–229`. The same general problem applies to money credited during that wait. Preserve consent or recheck before final deletion.

**High — an unknown shop answer can leave an order chargeable.** For a young open order, an unknown state with zero returned money goes to staff but remains `asked` until a day passes. `finish` can still charge it. TILL-4 says the open order must end. `W:167`, `Hearing:19,36–37,88–96`, `Till/Program:81–87`. Main has the same defect at M `Hearing:36–37`. There is already a repair to borrow on **origin/fix/till-1227**, `src/Till/Hearing.cs:36–37`, `tests/TillTests.cs:88–105`. Adapt it to the new journalled `GiveUp`.

**High — the public purchase contract breaks old callers.** Main accepts a pack and price. The source requires coin quantity, currency and price, removes the pack list, and requires an exact list of affected items for a refund. An old caller cannot supply those. M `src/Contract/Words.cs:147–163`, `SPEC.md:236`, source `src/Contract/Words.cs:148–177`, `Till/Program:68–73`, `Hearing:135–136`. Keep compatibility or introduce an explicit new contract and migrate callers together.

**High — a failed pass can earn daily coins.** The visit is committed before the pass is signed. Signing can subsequently return `try-again`, while the background worker still awards the coins. `Requests:73–78`, `src/Door/Pass/Passes.cs:31–36`, `src/Door/Door/Signers.cs:110–113`, `Purse:109–119`. The promise says a day on which a pass was given. `W:183`. Test unavailable signing keys during the first pass of a day.

**High — turning off daily awards strands already-earned visits.** The worker exits when `VisitCoins` becomes zero, although existing rows contain the original promised amount. The deletion check also stops looking for those rows, and deletion removes them. `Purse:99–103`, `Requests:125`, `src/Door/Door/Accounts.cs:153–162,226`. Stop creating new awards when disabled, but drain outstanding ones.

**High — the source’s test setup changes PostgreSQL durability for the whole managed server.** `tests/Shared.cs:9` disables durability. `src/Kit/Pg.cs:35–45` issues `ALTER SYSTEM SET fsync` and reloads configuration. It excludes an explicitly supplied `ONLINE_PG` server, but the managed server setting survives the test process. Leave this unrelated change out.

**Medium — a partial refund can lose its reason.** For `asked` or `support`, `Because` returns the reason without recording a lock. The partial-refund path discards that return value and records only `part-refund`. Staff cannot recover the actual reason from this path. `Hearing:26–35,60–72`, `Reading:22–30`. This contradicts `W:179`.

**Medium — an unsolicited full refund can produce no inbox entry.** If the first answer received is already `back`, the order changes state without first creating a lot. The inbox insertion requires that lot. `Hearing:35,180–188`, `W:184`. Test a bank refund discovered before the first credit.

**Medium — refund receipts disappear from some repeat answers.** The refund route and purse use the receipt reader. Repeating `buy` or `finish` for an already refunded order returns only its number and state. `Till/Program:74,82,89–92,109–114`, `Reading:14–17`, `src/Contract/Words.cs:159–162`. `tests/TillTests.cs:209–216` checks the refund route and purse only.

**Medium — the eight-purse bound is false.** Eight is the participant limit of one shared order. A bought lot can pay towards several completed shared orders. Refunding it locks the union of their participants, which can exceed eight. `W:207`, `Books:43–52`, `Share:24,49,160–161`, `tests/ShareTests.cs:148–156`. Either bound that fan-out or correct the promise and test the larger transaction.

**Medium — the daily reward parser accepts invented reasons.** Its comment says only `visit:YYYY-MM-DD`. The expression accepts any one-to-twenty lowercase letters before the date. `Books:182–191`. The existing `party:` tests use a day already counted, so they prove the daily cap without proving the reason restriction. `tests/TillTests.cs:265,271`.

**Medium — the report reader repeats substantial work.** Every returned row is booked before the set is consulted for duplicate detection. Repeated pages of tied timestamps repeat both database transactions per row, and `Quiet` issues another update even when already quiet. `Till/Program:167–172,185–196`, `Hearing:107`. The accounting protections prevent ordinary duplicate credit, but the workload is real. The purse also scans its lot list twice per order at `Reading:55,59`. Borrow the lookup approach from `origin/fix/door-1227`, `src/Till/Reading.cs:36`.

**2. Suspected problems requiring a running test**

**Critical — bank refund racing our refund.** Delay the stand-in’s `pay-back` call, allow the bank to refund after the till’s preliminary question, then complete our call. The stand-in explicitly counts a second refund in that case. `Till/Program:149–156`, `src/PretendShop/Program.cs:25–28,41,66–70,76–78`. `tests/TillTroubleTests.cs:61–64` covers the bank getting there beforehand. The dangerous interval is between the question and the action. This is inherited, and no real store adapter exists yet.

**High — a newly imposed buying lock can race `finish`.** The till reads the account lock and country switches, releases the transaction, then calls `Charge`. Arrange a fraud report or staff shutdown between those operations. Check whether a call that had not yet gone out can still take money. `Till/Program:81–87`, `Hearing:64–76`, `Books:242–249`, `W:179,185`.

**High — overlapping looks requests can temporarily prefer an older entitlement.** Door samples its clock before fetching the things. Two requests can therefore receive their till snapshots in the opposite order to their statement numbers. Before the removal news arrives, the city compares the timestamp-derived number against its cached statement. Test both response orders with an existing cached statement and a refund between the reads. `Purse:161–170`, `src/Contract/CityGate.cs:178–185`, `tests/OutTests.cs:131–139`.

**Medium — a second restore may widen the remembered journal-loss period.** A previous loss marker can be carried forward, and `NewLife` then sets the loss boundary using the new current time. A later refund of an unspent order made after the original loss might generate unnecessary removal news. `src/Shell/Opening.cs:32,47,53,59`, `Reading:163`, `Hearing:192–196`, `Share:164`. Extend `tests/OutTests.cs:94–104` to assert absence of news for a newer unaffected order.

**3. Main’s later repairs that must win**

**#30 — TILL-9, financial safety.** Keep main’s two 36-hour deadlines, single checker under advisory lock 7103, due-time recheck inside that lock, 60-second database limit with 65-second client allowance, and timeout backoff from one minute to one hour. Wrong sums still shut sales immediately. Add the source’s new accounting checks and shared-order expiry to that implementation. M `Reading:14–19,48`, `Till/Program:158–173,204–214`, `tests/TillTroubleTests.cs:130–165`, `faults/run.py:186–191,201`. Source additions `Reading:97–105`, `Till/Program:251–258`.

**#32 — DEL-6 and TILL-13, safe deletion.** Keep main’s `door.till_used()` and missing-address refusal. Add the source’s held shared coins, visits still in transit, and visits delivered during the balance check. Preserve both checks alongside the existing in-flight purchase check. M `SPEC.md:112,137`, `db/012-till-used.sql:1–4`, `Requests:125–127`, `tests/TillDoorTests.cs:86–111`, `faults/run.py:287`. Source `Purse:53–57`, `Requests:125–126`, `src/Door/Door/Accounts.cs:157–162`.

**#33 — SHELL-12 and SHELL-17, service health.** Keep `/v1/live`, `/v1/ready`, the old `/v1/well`, the fresh writable-database probe, one shared probe per second, two-second wait and read-only database handling. Merge the new long-refund request handling and consistent purse snapshot into main’s web code. M `src/Shell/Ready.cs:16–32,35–65`, `src/Shell/Web.cs:61,130`, `Requests:64`, `Till/Program:58`, `src/Vo/Program.cs:95`, `tests/HealthTests.cs:32–84`, `faults/run.py:121–129`. Source `src/Shell/Web.cs:81–90`, `src/Shell/Work.cs:80–87`.

**#31 — DOOR-12, cleanup without blocking play.** Keep main’s expiry indexes, independent sweep worker, small separately committed batches and skipping of locked rows. Register the new `Changes` and `Visits` workers beside it. Keep the one-hour visit grace period while moving old visit cleanup into bounded batches. M `db/010-sweep.sql:1–9`, `src/Door/Door/Accounts.cs:219–263`, `src/Door/Program.cs:26,33,87–98`, `tests/SweepTests.cs:33–62`, `faults/run.py:149–153`. Reject the source’s old inline sweep at `src/Door/Program.cs:65` and `src/Door/Door/Accounts.cs:231–245`. New visit cleanup is at `:157`.

**Keep main’s surrounding infrastructure.** Retain its solution, projects, build scripts, workflows, health and sweep tests, fault runner and model runner. In particular, retain the matching 1,000 setting in M `src/Door/Door/Settings.cs:11` and `src/Kit/Client.cs:100`. The source changes both to 480 without a shop promise requiring it.

**4. Every database step and its new number**

Main and source share steps **001–009**. Keep those unchanged. Main already owns **010-sweep** and **012-till-used**. Leave its gap at 011 alone. Append the nine incoming files in their existing order. Main embeds SQL and runs each script once in its own transaction. M `src/Kit/Kit.csproj:14`, `src/Kit/Pg.cs:77–85`. The following numbering is against the actual main inspected.

**010-report → 013-report.sql** — remember the earliest unresolved shop-report moment in `till.sales.stuck`. `db/010-report.sql:1–2`. TILL-15.

**011-found → 014-found.sql** — distinguish found lots from bought lots and prohibit a lot being both. `db/011-found.sql:1–2`. TILL-6.

**012-out → 015-out.sql** — create the ordered change feed, transaction-held counter, restore and loss markers, Door’s delivery position, optional journal reference and removal number on city news, and city capability flag. `db/012-out.sql:1–16`. OUT-1 through OUT-8.

**013-why → 016-why.sql** — store refund reason, create per-order and per-reason buying locks, review status and open-lock index. `db/013-why.sql:1–6`. TILL-17.

**014-wares → 017-wares.sql** — separate visibility from sale, permit an absent price, require a price for anything on sale. `db/014-wares.sql:1–2`. TILL-22.

**015-price → 018-price.sql** — replace packs with versioned currency prices, change amount limits, store country, currency, price version, tax and charge time, add raw shop totals and staff switches. `db/015-price.sql:1–22`. TILL-16, 19 and 24. **Redesign the destructive part before landing.** The sample price rows exist in test setup at `src/Kit/Stack.cs:97–100`. This SQL creates no usable price table contents itself.

**016-found → 019-found.sql** — daily reward ledger, account-recognition flag, Door’s persistent visit queue and due index. `db/016-found.sql:1–10`. TILL-20 and DEL-6. This second `found` file does different work from step 014.

**017-waits → 020-waits.sql** — create the ordered purse inbox and record whether the player personally requested a refund. `db/017-waits.sql:1–8`. TILL-21.

**018-share → 021-share.sql** — shared orders, named participants and fixed contributions, held spending, one live contribution per player, expiry indexes and shared-order inbox entries. `db/018-share.sql:1–14`. SHARE-1 through SHARE-7.

**Two numbering dependencies.** Step 020 creates a numeric inbox key, while the final C# writes and reads a string. Step 021 changes it to text. Make step 020 use text from inception if the inbox must ship independently. `db/017-waits.sql:2`, `db/018-share.sql:12`, `Books:204–211`, `Reading:56–61`. Also, the separate **origin/migrate** branch already contains `db/013-steps.sql:1–2` and enforces increasing numbers in `tools/steps.sh:2–9`. If that lands first, shift the nine proposed numbers to **014–022**.

**5. What the newer shop actually adds, promise by promise**

**TILL-6 — spending order and consistent purse.** Found coins first, then gifts, then bought coins, oldest within each kind. The answer reports the split. Changed gift retries are refused. The purse is read from one database snapshot. `W:169`, `Books:115–139,155–162`, `Till/Program:67`, `src/Shell/Work.cs:80–87`, `tests/TillTests.cs:114–124,154–171`.

**TILL-11 — full purse and late charges.** The 50,000 limit counts free, frozen, pending and held shared coins. Giving up an order is journalled. A late charge that no longer fits creates the credit and automatic refund wish together. A refused refund leaves the coins with the buyer. `W:174`, `Books:54–55`, `Hearing:41–43,109–119,149–160`, `tests/TillTests.cs:73–101`.

**TILL-15 — read the whole shop report.** A short page does not end a reading. Revisit tied timestamps, enlarge pages, detect unresolved moments and malformed timestamps, retain the earliest gap through backups, and require resolution or staff intervention after restore. `W:178`, `Till/Program:175–207`, `Reading:165–170`, `tests/TillReportTests.cs:11–63`.

**TILL-16 — buy an amount in the buyer’s currency.** The shop supplies country, currency and buying status. The player chooses 100–10,000 coins in permitted increments. Only the latest price table counts. The order preserves its original price and tax. Missing current prices stop new sales after restore. `W:181`, `Books:74–109`, `Hearing:44–46`, `Reading:170`, `src/Till/Settings.cs:11–15`, `tests/TillPriceTests.cs:11–55`.

**TILL-17 — refund reasons and buying locks.** Bank, fraud, absent and unknown reasons lock buying immediately, including partial refunds and refunds waiting behind the flood limit. Staff must name the outstanding reasons to unlock. The decision survives replay. `W:179`, `Hearing:26–35,59–86`, `Till/Program:81–92,125`, `tests/TillWordsTests.cs:15–60`.

**TILL-19 — monthly reconciliation.** Compare the books with the shop’s own reported figures by UTC charge month, country and currency. Show charged amount, tax, refunds and differing orders, including reports the books cannot accept. `W:182`, `Till/Program:167–172`, `Hearing:49–58`, `Reading:69–81`, `tests/TillPriceTests.cs:66–92`.

**TILL-20 — staff gifts and visit rewards.** Door records the player’s identity before the first gift. Optional UTC visit rewards retry when the till is unavailable, with one lot per day and 300 coins per month. `W:183`, `Books:164–197`, `Purse:96–120,195–201`, `Requests:76`, `tests/TillDoorTests.cs:87–115`, `tests/TillTests.cs:259–274`.

**TILL-21 — purse inbox.** Gifts, found coins, unsolicited refunds and shared-order changes wait until acknowledged. Oldest 100 first, with a remaining count. Acknowledgement is journalled and the money takes effect immediately. `W:184`, `Books:202–220`, `Reading:56–59`, `Hearing:186–187`, `tests/TillTests.cs:282–314`.

**TILL-22 — catalogue controls.** Visibility and availability are independent. An item may be visible without a price. Previously acquired items survive removal from sale, and staff see missing catalogue names. `W:180`, `Books:121`, `Reading:31,63–66`, `tests/TillWaresTests.cs:12–32`.

**TILL-24 — targeted shutdowns.** Staff can independently close coin sales, shared purchases or a country, recording who and why. Open orders cannot be newly charged while closed. Spending, leaving shared orders and refunds remain available. `W:185`, `Books:100–102,240–249`, `Till/Program:81–92,128`, `Share:52,90`, `tests/TillPriceTests.cs:102–122`, `tests/ShareTests.cs:255`.

**TILL-25 — informed refunds and receipts.** Show the refund deadline and exactly which purchases will end. Reject a changed list with `look-again`. Accept long lists through both services. Preserve a refund receipt through replay. `W:186`, `Hearing:127–140,183`, `Reading:14–17,52–59`, `Purse:214`, `tests/TillTests.cs:193–216`, `tests/TillDoorTests.cs:118–122`.

**DEL-6 — additional deletion protection.** Count coins held in unfinished shared purchases and check visit rewards that are still travelling or arrived while the purse was being checked. `W:151`, `Purse:52–57`, `Requests:117–127`, `src/Door/Door/Accounts.cs:153–162`. Combine with main’s stronger missing-till rule.

**OUT-1 — record removal atomically.** Removing a purchased entitlement writes the city change in the refund transaction. `W:248`, `Hearing:180–202`, `tests/OutTests.cs:48`.

**OUT-2 — wait for the journal.** No removal escapes before its journal record is durable, and later records cannot pass it. `W:249`, `Reading:34–42`, `tests/OutTests.cs:58`.

**OUT-3 — no skipped removals across concurrency or restore.** A locked counter orders changes. Restore starts a higher number range and replays removals. Lost journals trigger conservative notification of possible former co-owners. `W:250`, `Hearing:192–205`, `Reading:160–164`, `Share:163–164`, `src/Shell/Opening.cs:47–65`, `tests/OutTests.cs:67–104`, `tests/ShareTests.cs:101–108`.

**OUT-4 — crash-safe delivery.** Door advances its position in the same transaction that writes the city news. `W:251`, `Purse:81–92`, `src/Door/Communities/Communities.cs:119–128`, `tests/OutTests.cs:108`.

**OUT-5 — city-specific news.** The city receives its own person number, its own removal threshold and the day. No item, amount or refund reason is transmitted. `W:252`, `Purse:89,126–127`, `src/Door/Communities/Communities.cs:158–159`, `tests/OutTests.cs:117`.

**OUT-6 — reject stale ownership statements.** The things and removal number come from one snapshot. Cities retain their highest removal threshold. Cities that have not announced support receive no bought items. `W:253`, `Reading:53–54`, `Requests:140`, `Purse:162–170`, `src/Contract/CityGate.cs:65,74,118,178–185`, `tests/OutTests.cs:131–139`.

**OUT-7 — cover every city.** Include cities learning of the player concurrently and cities currently offline. Skip deleted players while advancing the delivery position. `W:254`, `Purse:87–89`, `src/Door/Pass/Passes.cs:49–52,74–77`, `tests/OutTests.cs:148–158`.

**OUT-8 — removal speed and monitoring.** The target is under a minute. Door polls every five seconds and staff see unfetched changes older than ten minutes. `W:255`, `Purse:73–78`, `Reading:26,37`, `tests/OutTests.cs:28,166`. The timing target was not measured in this review.

**SHARE-1 — each pays from their own purse.** Contributions remain held against their original lots, following normal spending order and participating in hourly accounting checks. `W:203`, `Books:129–149`, `Share:58–66`, `Reading:97–105`, `tests/ShareTests.cs:37`.

**SHARE-2 — fixed, even shares.** Divide the price evenly, distribute spare coins to the first participants and complete once when the last contribution arrives. `W:204`, `Share:53–59,95–100`, `tests/ShareTests.cs:49–62`.

**SHARE-3 — leave, close, expire and retry.** Withdraw a named contribution while open. Remember duplicate payment requests. Return each player’s own coins on closure or seven-day expiry. `W:205`, `Share:23,70–86,105–142`, `tests/ShareTests.cs:74–98,117–146`.

**SHARE-4 — refunds unwind shared ownership.** A freeze or refund wish removes only the affected open contribution. A completed purchase ends for everyone when one payment goes back. The others recover their coins and receive inbox and city updates. `W:206`, `Share:145–158`, `Hearing:184–196`, `tests/ShareTests.cs:148–189`.

**SHARE-5 — one coordinated reversal.** Lock affected purses in account order, recheck participation, retry if necessary and perform the reversal under one refund journal entry. `W:207`, `Books:43–52`, `Share:28–33,160–161`, `Hearing:177`, `tests/ShareTests.cs:191–215`. The eight-purse qualification has the defect described above.

**SHARE-6 — wait 72 hours for bought coins.** Gift and found coins can participate immediately. A buying lock still permits spending eligible coins already owned. `W:208`, `Share:23,52–58,89–93`, `Books:132–137`, `tests/ShareTests.cs:217–229`.

**SHARE-7 — invited players only.** Two to eight people known to the same city, using city-local numbers. Five open orders per opener. Show 100 orders with priority for open orders the player started or funded. `W:209`, `Purse:145–153,174–193`, `Share:24,49–55,169–178`, `tests/ShareTests.cs:112,231–253`.

**Existing promises remain existing.** TILL-1–5, 7–8, 10, 12 and 14 and LOOKS-1–2 already exist on main. Round 2 extends their implementation where necessary. Main’s TILL-9 and TILL-13 wording is stronger. Compare M `SPEC.md:125–138,180–181` with `W:164–177,246–247`.

**6. What the draft promises but the source does not deliver**

**The real store is absent.** Real mode selects `NoShop`, whose methods all report that the shop is unavailable. `Till/Program:24`, `src/Till/Shop.cs:81–90`. The richer stand-in is intentional. `Draft:5–9,49`.

**No automatic completion after agreement without a finish request.** The draft describes charging an agreed order. The stand-in knows `Agreed`, but the till’s shop record omits that field. The background worker asks about orders and handles refunds. Only `finish` issues the charge. `Draft:61–62`, `src/PretendShop/Program.cs:24,35,39`, `src/Till/Shop.cs:13`, `Till/Program:81–87,149–156,239–247`.

**No general three-returns-in-90-days review rule and no purse breakdown by lot origin.** The draft describes both. The final contract exposes the origin split on spending, while the purse exposes aggregate balances. `Draft:136–137,177`, `src/Contract/Words.cs:169–177`, `Books:62–70`, `Hearing:63–65`.

**The draft’s universal retry rule is stronger than the implementation.** A repeat spend checks the item but ignores a changed maximum price. Opening a shared order similarly omits the maximum from its retry comparison. Ordinary buying and spending also have separate uniqueness rules. `Draft:132`, `Books:62–67,118–122`, `Share:37–43,70–76`, `db/004-till.sql:27,45`.

**Deliberately deferred or superseded.** TILL-18 waits for evidence that the real store needs the callback. LIST-1–8 belong to a future parcel. There is no TILL-23 in the merged promise list. The implemented internal routes are `/v1/out` and `/staff/till/unlock`. The restore implementation deliberately raises looks numbers rather than keeping the draft’s original numbers. `Draft:80,103–128,140–142,150,170`, `W:178–186,250`, `Till/Program:119,125`, `Reading:163`, `tests/TillRestoreTests.cs:26`.

**7. Recommended pull-request order**

Main requires one promise per PR, roughly under 400 lines, the promise and test together, a planted fault for dangerous changes and two independent reviews. M `CONTRIBUTING.md:3–10`. The sequence below follows the source’s intended order at `Draft:166–170`, adjusted for database dependencies. Each arrow means a separate PR. Split a large promise further along the indicated boundaries.

**First — repair existing money handling.** Unknown shop state ends an open order → TILL-15 short pages and tied timestamps → TILL-15 retained gaps and restore, integrated with main’s two deadlines → TILL-6 spending order and split → TILL-6 consistent purse. Bring the `found` flag with spending order. The source’s snapshot test locks `till.out`, so adapt its synchronization before OUT lands or move that test immediately after OUT. `tests/TillTests.cs:114–124`, `Draft:170`.

**Second — remove refunded things everywhere.** OUT-1 transaction and schema → OUT-2 journal barrier → OUT-3 counters and replay → OUT-3 lost-journal cases → OUT-5 city news format → OUT-6 capability and statement checks → OUT-4 atomic delivery → OUT-7 concurrent city membership → OUT-8 timing and monitoring. Include the replay-interface changes in all implementations together. `src/Shell/Opening.cs:10,59–65`, `src/Door/Front/Restore.cs:18`, `Reading:163`, `tests/LargeTests.cs:45`.

**Third — prices and shop decisions.** TILL-17 reasons and locks → TILL-22 catalogue switches → TILL-16 compatible schema and old-journal restore → TILL-16 price lookup and buyer identity → TILL-16 purchase contract and callers → TILL-19 raw report capture → TILL-19 reconciliation → TILL-24 switches. Keep the old purchase path usable until the replacement and callers agree. Update the test and load clients with the contract. `src/Kit/Stack.cs:97–100`, `src/Kit/Shopping.cs:41`, `src/Kit/Load.cs:71`, `src/Vo/Program.cs:181–185`.

**Fourth — protect balances and add rewards.** TILL-11 accounting limit → TILL-11 failed and late-order replay → TILL-20 recognised accounts and gifts → TILL-20 daily ledger → TILL-20 pass issuance and retry queue → DEL-6 deletion checks → TILL-21 inbox and acknowledgement → TILL-25 refund preview and confirmation → TILL-25 receipts and long requests. Keep the daily award setting disabled until the deletion and signing cases pass. `W:151,174,183–186`, `Requests:76,117–127`, `Hearing:127–145`.

**Last — shared purchases.** SHARE-1 held contributions and accounting → SHARE-2 fixed division and completion → SHARE-3 leave and duplicate requests → SHARE-3 close, expiry and crash recovery → SHARE-5 ordered multi-purse locking → SHARE-4 refund and freeze handling → SHARE-6 maturity rules → SHARE-7 city-facing invitations and routes. Exercise deletion during a completed share before exposing it. The rest of the shop can ship without SHARE. `Draft:170`, `W:203–209`, `tests/ShareTests.cs:37–255`.

**8. Checks that must travel with the code**

**Renumber two planted faults.** `faults/run.py:223` names `db/014-wares.sql` and must follow it to `017-wares.sql`. `:227` names `db/012-out.sql` and must follow it to `015-out.sql`. The runner requires exactly one matching source location at `:434–437`.

**Rename one duplicate fault.** `sameLife` already belongs to SHELL-5 at `faults/run.py:115` and is reused for OUT-3 at `:228`. The runner constructs and cleans work directories by fault name at `:428–432`. Parallel runs can interfere.

**Add the new models to main’s actual check command.** Main’s selector covers restore, till, pass and leave. It misses the source’s OUT, price, limit and SHARE models. M `tools/check.sh:4–14`, source `models/checks.txt:41–42,50–80`, `models/lots.als:50–63`, `models/share.als:53–59`. Keep main’s Linux-compatible runner. The source version contains machine-specific assumptions at `models/run.sh:5,9,14`.

**Release bar.** Require a populated-main upgrade and an old-journal-only restore, an incomplete report persisting beyond 36 hours, a missing till address after restore, a refund racing the bank, a failed first pass, disabling awards with pending visits, and deletion during a shared refund. Preserve main’s health, sweep and timeout regression suites alongside the new shop suites. The source contains substantial test coverage, but none of those results was independently demonstrated in this read-only review.