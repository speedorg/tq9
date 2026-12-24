#!/bin/bash
# run-alloy.sh [command names]: one process per command. s_/i_ must hold, f_ must be broken, seen must exist.
cd "$(dirname "$0")"; E=${E:-$PWD/../run/models}; O=$E/logs/alloy; mkdir -p $O
one() { s=$SECONDS; d=$O/$1; rm -rf "$d"
  timeout ${LIMIT:-600} java -jar $E/tools/alloy.jar exec -f -s glucose -c $1 -o "$d" rights.als > "$d.log" 2>&1; r=$?
  if [ $r = 124 ]; then got=TIME; elif grep -qiE "error|exception" "$d.log"; then got=FAILED; elif grep -q "UNSAT" "$d.log"; then got=none; elif grep -q "SAT" "$d.log"; then got=found; else got=FAILED; fi
  case $1 in s_*|i_*) w=none;; *) w=found;; esac
  printf '%-6s rights %-10s example %-6s %3s s\n' $([ $got = $w ] && echo OK || echo WRONG) $1 $got $((SECONDS-s)); }
export -f one; export E O LIMIT
want=${@:-$(grep -oE '^(s|i|f)_[a-z]+|^seen' rights.als)}; n=$(echo $want | wc -w)
printf '%s\n' $want | xargs -P 3 -I{} bash -c 'one {}' | tee $O/last.txt; ok=$(grep -c '^OK' $O/last.txt); echo "$ok of $n checks OK"; [ $n -gt 0 ] && [ $ok = $n ]
