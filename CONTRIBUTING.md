# How a change gets in

One command checks a change: `bash tools/check.sh` (needs the .NET SDK of `global.json`, Docker, Node and Java; `tools/cloud-setup.sh` loads the SDK and starts Docker on a fresh Linux machine; not as root, for root writes where nobody may). It builds, runs all tests against a real PostgreSQL and the quick runs of the models. By hand, when their part changes: `python faults/run.py . <name>` (planted faults) and `models/run-alloy.sh`.

1. One promise of `SPEC.md` per pull request, under about 400 lines. The promise and its test change in the same pull request.
2. A dangerous promise gets a planted fault in `faults/run.py`: the test must go red with it.
3. `check` is green.
4. Two independent reviews at high effort, by two different reviewers, on every change. A true finding is fixed with a test; a false one is answered in one sentence. Then the thread is resolved.
5. The review on GitHub starts by itself only where money, login or a restore is touched, once when it is opened, not on every push. Other reviewers may come; nobody waits for them.
6. Only then `gh pr merge --auto`: it waits for `check`, not for the reviews. The merge queue does the rest.

## A step in db/

- A new file with the next number; what is on main never changes. Only additions: yesterday's program goes on running on the new database. The order is: add, write both, read the new, remove 30 days later.
- `Online__Database=<the user of the steps> Door migrate` runs what is missing, before the new program starts. The database belongs to that user (here `steps`); the users `door` and `till` are there before the first step, and a step says what they may do.
- It runs while people play. So all of it together may take 5 seconds, then it is undone: a table of any size is filled by the program in batches, not by a step. An index on a table that grows is a file `012-words.outside.sql` with exactly these two commands:

```sql
drop index concurrently if exists door.words;
create index concurrently words on door.account (words);
```

- If such an index stops half way, run `Door migrate` again soon: a broken unique one already refuses doubles.
- A step that did well here and cannot run on the real tables holds up all that come after it, and it cannot be changed any more. Write a later step that reaches the same another way and harms nobody where the first one ran. Then the user of the steps sets the first one aside, `insert into public.schemaversions (scriptname, applied) values ('014-words.sql', now())`, and runs them again.

## Yesterday's program

While an update runs, and when it has to be undone, the program of yesterday works on what today's has written. `BASE=<commit> bash tools/check.sh yesterday` runs both side by side; on GitHub the base of the change is yesterday. This part and `tools/steps.sh` are not in the plain `check.sh`: they need a commit to compare with.

- A new kind of act in the journal, or a new field that changes what an act means: one release reads it, the next one writes it. A field is left out only when the program of yesterday can do without it.
- A request, an answer or a setting that yesterday's program needs stays for one release more.

Never in this repository: names of people, products or companies, addresses of private networks, keys (also no test keys that look real). What was pushed once stays public, so the whole diff is searched before every push.
