#!/bin/bash
# A step of db/ that is on main ran somewhere already: it never changes, and a new one comes after all of them (SHELL-9). tools/steps.sh <commit of main>
set -eu; export LC_ALL=C; cd "$(dirname "$0")/.."; last=$(git ls-tree --name-only "$1" db/ | sort | tail -1); bad=0
while read -r how file; do
  [ -n "$how" ] || continue
  if [ "$how" != A ]; then echo "$file is on main and must stay as it is: write a new step"; bad=1
  elif ! [[ $file =~ ^db/[0-9]{3}-[a-z-]+(\.outside)?\.sql$ ]]; then echo "$file: a step is called db/012-words.sql or db/012-words.outside.sql"; bad=1
  elif [[ ${file:3:3} < ${last:3:3} || ${file:3:3} == "${last:3:3}" ]]; then echo "$file must have a higher number than $last"; bad=1
  elif grep -qiE '(^|;)\s*(commit|rollback)\s*;' "$file"; then echo "$file: the step is one transaction, it does not end it itself"; bad=1; fi
  if [[ $file == *.outside.sql && $how == A ]]; then
    name=$(grep -oE 'if exists \w+\.\w+' "$file" | head -1 | sed 's/.*\.//'); ! git grep -qwF "${name:-?}" "$1" -- db || { echo "$file: there is a ${name:-?} in an older step already, and this one would remove it"; bad=1; }
  fi
  last=$file
done <<< "$(git diff --name-status --no-renames "$1" HEAD -- db)"
[ $bad = 0 ] && echo "steps: those of main are as they were" || exit 1
