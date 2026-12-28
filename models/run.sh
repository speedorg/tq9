#!/bin/bash
# run.sh <file> <module> <what> <holds|breaks>   what = all | one invariant | T:<temporal>
# run.sh all [pattern]     lines of checks.txt that match, three at a time. Run it on the other machine: /tmp/models/models
# Logs: /tmp/models/logs. "breaks" counts only when TLC itself reports a violation.
cd "$(dirname "$0")"; E=${E:-/tmp/models}; export QUINT_HOME=$E/quint-home; mkdir -p $E/logs
if [ "$1" = all ]; then
  want=$(grep -v '^#' checks.txt | grep "^${2:-.}"); n=$(echo "$want" | grep -c .); [ $n -gt 0 ] || { echo "no line of checks.txt matches"; exit 1; }
  # others work on the other machine too: two threads for a model and the lowest priority there
  [ "$(hostname | tr A-Z a-z)" = the other machine ] && { export WORKERS=2; powershell -NoProfile -Command "(Get-Process -Id $(cat /proc/$$/winpid)).PriorityClass = 'Idle'"; }
  echo "$want" | xargs -P ${JOBS:-3} -L 1 bash "$PWD/run.sh" | sort | tee $E/logs/last.txt
  ok=$(grep -c '^OK' $E/logs/last.txt); echo "$ok of $n checks OK"; [ $ok = $n ]; exit      # what did not run is not OK
fi
W=(); [ -n "$WORKERS" ] && { echo "{\"workers\": $WORKERS}" > $E/logs/tlc-$WORKERS.json; W=(--tlc-config $E/logs/tlc-$WORKERS.json); }
F=$(cygpath -m "$PWD/$1.qnt"); N=$1-$2-${3/:/}; L=$E/logs/$N.log; T=$(mktemp -d); s=$SECONDS
case $3 in all) X=--search-observations;; T:*) X="--no-invariant --temporal ${3#T:}";; *) X="--invariants $3";; esac
(cd $T; node $E/tools/node_modules/@informalsystems/quint/dist/src/cli.js verify --backend tlc --server-endpoint localhost:$((10000 + $$ % 9000)) --main $2 "$F" $X "${W[@]}") > $L 2>&1; r=$?; rm -rf $T
if grep -aq '^\[ok\]' $L && [ $r = 0 ]; then got=holds; elif grep -aq '^\[violation\]' $L; then got=breaks; else got=FAILED; fi
[ $got = $4 ] && k=OK || k=WRONG
[ "$3" = all ] && grep -aq 'was not observed' $L && k=WRONG-unseen
printf '%-6s %-7s %-14s %-20s %-7s %9s states %4s s\n' $k $1 $2 $3 $got "$(grep -aoE '[0-9,]+ distinct states found' $L | cut -d' ' -f1 | tr -d , | sort -n | tail -1)" $((SECONDS-s))
[ $got = FAILED ] && tail -5 $L | cut -c1-200 >&2; true      # did not run at all: say why
