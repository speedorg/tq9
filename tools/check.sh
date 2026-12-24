#!/bin/bash
# Everything a change must pass: build, all tests against a real PostgreSQL (Docker), the quick model runs. tools/check.sh [part]: till, trips, rest, models; nothing = all of them.
set -eu; cd "$(dirname "$0")/.."; D=${DOTNET:-dotnet}; P=${1:-all}; mkdir -p run
if [ $P = models ] || [ $P = all ]; then
  export E=$PWD/run/models; mkdir -p $E/tools $E/logs $E/quint-home
  (cd $E/tools && [ -d node_modules ] || npm install --silent --no-audit --no-fund @informalsystems/quint@0.35.1)
  JOBS=4 bash models/run.sh all '\(restore\|till\|pass\|leave\)' || exit 1
  [ $P = all ] || exit 0
fi
$D build Online.slnx -c Release -v q --nologo -tl:off -clp:NoSummary -p:RestoreLockedMode=true
# rest is everything that is in no other part: a new class of tests is never left out
case $P in till) W=(-class "*.Till*" -class "*.Keeper*");; trips) W=(-class "*.Trips*");; rest) W=(-class- "*.Till*" -class- "*.Keeper*" -class- "*.Trips*"); python3 -X utf8 faults/run.py . "" places;; all) W=(); python3 -X utf8 faults/run.py . "" places;; *) echo "no part $P"; exit 1;; esac
$D exec tests/bin/Release/net10.0/Online.Tests.dll -maxthreads 4 "${W[@]}" > run/tests.txt 2>&1 < /dev/null && T=0 || T=$?
grep -vE '^\s+at (System|Npgsql|Microsoft|Xunit)' run/tests.txt | tail -150; exit $T
