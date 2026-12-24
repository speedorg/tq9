#!/bin/bash
# Everything a change must pass: build, all tests against a real PostgreSQL (Docker), the quick model runs. tools/check.sh, about 5 minutes.
set -eu; cd "$(dirname "$0")/.."; D=${DOTNET:-dotnet}; mkdir -p run
$D build Online.slnx -c Release -v q --nologo -tl:off -clp:NoSummary -p:RestoreLockedMode=true
[ -f tests/Tests.csproj ] || { echo "no tests yet"; exit 0; }
[ ! -f faults/run.py ] || python3 faults/run.py . "" places                      # does every planted fault still find its place?
models() {
  [ -d models ] || return 0
  export E=$PWD/run/models; mkdir -p $E/tools $E/logs $E/quint-home
  (cd $E/tools && [ -d node_modules ] || npm install --silent --no-audit --no-fund @informalsystems/quint@0.35.1)
  JOBS=2 bash models/run.sh all '\(restore\|till\)'
}
models > run/models.txt 2>&1 & M=$!
$D exec tests/bin/Release/net10.0/Online.Tests.dll -maxthreads 4 > run/tests.txt 2>&1 < /dev/null && T=0 || T=$?
grep -vE '^\s+at (System|Npgsql|Microsoft|Xunit)' run/tests.txt | tail -150
wait $M && R=0 || R=$?; cat run/models.txt
echo "tests $T, models $R"; [ $T = 0 ] && [ $R = 0 ]
