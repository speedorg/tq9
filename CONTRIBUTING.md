# How a change gets in

One command checks a change: `bash tools/check.sh` (needs the .NET SDK of `global.json`, Docker, Node and Java; `tools/cloud-setup.sh` loads the SDK and starts Docker on a fresh Linux machine; not as root, for root writes where nobody may). It builds, runs all tests against a real PostgreSQL and the quick runs of the models. By hand, when their part changes: `python faults/run.py . <name>` (planted faults) and `models/run-alloy.sh`.

1. One promise of `SPEC.md` per pull request, under about 400 lines. The promise and its test change in the same pull request.
2. A dangerous promise gets a planted fault in `faults/run.py`: the test must go red with it.
3. `check` is green.
4. Two independent reviews at high effort, by two different reviewers, on every change. A true finding is fixed with a test; a false one is answered in one sentence. Then the thread is resolved.
5. The review on GitHub starts by itself only where money, login or a restore is touched, once when it is opened, not on every push. Other reviewers may come; nobody waits for them.
6. Only then `gh pr merge --auto`: it waits for `check`, not for the reviews. The merge queue does the rest.

Never in this repository: names of people, products or companies, addresses of private networks, keys (also no test keys that look real). What was pushed once stays public, so the whole diff is searched before every push.
