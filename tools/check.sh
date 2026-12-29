#!/bin/bash
# Everything a change must pass: build, all tests against a real PostgreSQL (Docker), the quick model runs. tools/check.sh [part]: till, trips, rest, models, pass, yesterday; nothing = all but the last.
set -eu; cd "$(dirname "$0")/.."; D=${DOTNET:-dotnet}; P=${1:-all}; mkdir -p run
if [ $P = models ] || [ $P = pass ] || [ $P = all ]; then
  # the largest model is one of pass: on a machine of its own it is done in time
  case $P in models) M='\(restore\|till\|leave\|limit\|price\|out\|share\)';; pass) M=pass;; *) M='\(restore\|till\|pass\|leave\|limit\|price\|out\|share\)';; esac
  export E=$PWD/run/models; mkdir -p $E/tools $E/logs $E/quint-home
  (cd $E/tools && [ -d node_modules ] || npm install --silent --no-audit --no-fund @informalsystems/quint@0.35.1)
  JOBS=4 bash models/run.sh all "$M" || exit 1
  [ $P = all ] || exit 0
fi
if [ $P = yesterday ]; then
  # the programs of the commit this one is based on (BASE, else main), built beside ours (SHELL-19)
  Y=run/yesterday; rm -rf $Y; mkdir -p $Y; git archive "${BASE:-origin/main}" | tar -x -C $Y
  (cd $Y && $D build src/Vo/Vo.csproj -c Release -v q --nologo -tl:off -clp:NoSummary -p:RestoreLockedMode=true); export ONLINE_YESTERDAY=$PWD/$Y/src/Vo/bin/Release/net10.0
fi
$D build Online.slnx -c Release -v q --nologo -tl:off -clp:NoSummary -p:RestoreLockedMode=true
# rest is everything that is in no other part: a new class of tests is never left out
case $P in till) W=(-class "*.Till*" -class "*.Keeper*");; trips) W=(-class "*.Trips*");; yesterday) W=(-class "*.Yesterday");; rest) W=(-class- "*.Yesterday" -class- "*.Till*" -class- "*.Keeper*" -class- "*.Trips*"); python3 -X utf8 faults/run.py . "" places;; all) W=(-class- "*.Yesterday"); python3 -X utf8 faults/run.py . "" places;; *) echo "no part $P"; exit 1;; esac
$D exec tests/bin/Release/net10.0/Online.Tests.dll -maxthreads 4 "${W[@]}" > run/tests.txt 2>&1 < /dev/null && T=0 || T=$?
grep -vE '^\s+at (System|Npgsql|Microsoft|Xunit)' run/tests.txt | tail -150
if [ $P = yesterday ] && ! grep -q 'Total: 2,' run/tests.txt; then echo 'yesterday: not both tests ran'; exit 1; fi
exit $T
