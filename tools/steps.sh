#!/bin/bash
# A step of db/ that is on main ran somewhere already: it never changes, and a new one comes after all of them (SHELL-9). tools/steps.sh <commit of main>
set -euo pipefail; export LC_ALL=C; cd "$(dirname "$0")/.."
git rev-parse -q --verify "$1^{commit}" > /dev/null || { echo "no commit $1: nothing was compared"; exit 1; }
last=$(git ls-tree --name-only "$1" db/ | sort | tail -1); changed=$(git diff --name-status --no-renames "$1" HEAD -- db); bad=0
no() { echo "$file$1"; bad=1; }
# in one line and without its comments; "code" = also without what stands in texts and in the bodies of functions
bare() { git show "HEAD:$1" | python3 -X utf8 -c '
import re, sys
text = r"(?<!\w)[eE]\x27(?:\\.|[^\x27\\])*\x27|\x27[^\x27]*\x27|(\$\w*\$).*?\1"
def of(m):
    if "/*" in m[0][2:] and m[0][:2] == "/*": sys.exit("a comment inside a comment")
    return " " if m[0][:2] in ("--", "/*") else " x " if "code" in sys.argv and m[0][0] != chr(34) else m[0]
print(re.sub(r"--[^\n]*|/\*.*?\*/|\x22[^\x22]*\x22|" + text, of, sys.stdin.read(), flags=re.S).replace("\n", " "))' "${2:-}"; }
while read -r how file; do
  [ -n "$how" ] || continue
  if [ "$how" != A ]; then no " is on main and must stay as it is: write a new step"; continue; fi
  [[ $file =~ ^db/[0-9]{3}-[a-z-]+(\.outside)?\.sql$ ]] || no ": a step is called db/012-words.sql or db/012-words.outside.sql"
  [[ ${file:3:3} > ${last:3:3} ]] || no " must have a higher number than $last"
  code=$(bare "$file" code); text=$(bare "$file")      # not in the pipe: there nobody would hear that it failed
  if grep -qiE '(^|;)\s*(begin|start|commit|end|rollback|abort|prepare\s+transaction)\b' <<< "$code"; then no ": the step is one transaction, it does not end it itself"; fi
  if grep -qiE '\b(lock|statement|transaction|idle_in_transaction_session)_timeout\b|\bset_config\b|\bpg_settings\b' <<< "$text"; then no ": how long a step may take is not for the step to say (SHELL-18)"; fi
  if [[ $file == *.outside.sql ]]; then
    name=$(grep -oiE 'if exists \w+\.\w+' <<< "$text" | head -1 | sed 's/.*\.//' || true)
    for older in $(git ls-tree --name-only HEAD db/); do
      [[ $older < $file ]] || continue
      old=$(bare "$older"); if grep -qiE "\bindex\s+(concurrently\s+)?(if\s+not\s+exists\s+)?${name:-?}\b" <<< "$old"; then no ": there is an index ${name:-?} in $older already, and this one would remove it"; fi
    done
  fi
  last=$file
done <<< "$changed"
[ $bad = 0 ] && echo "steps: those of main are as they were" || exit 1
