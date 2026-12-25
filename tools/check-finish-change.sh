#!/usr/bin/env bash
# Plays finish-change.sh in a throwaway repository, since a stray file it let through would be public for good.
# Usage: check-finish-change.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export GIT_CONFIG_GLOBAL="$work/gitconfig" GIT_CONFIG_NOSYSTEM=1
git config --global user.name check; git config --global user.email check@example.invalid; git config --global init.defaultBranch main

# GitHub is stood in for by a gh that says there is no pull request yet, and the checks by one that passes.
mkdir "$work/bin"
printf '#!/usr/bin/env bash\ncase "$*" in *title=*) echo 1 ;; esac\n' > "$work/bin/gh"; chmod +x "$work/bin/gh"
git init -q --bare "$work/origin.git"
git init -q "$work/start"; cd "$work/start"
mkdir -p tools eve-interface/Deploy eve-documentation
cp "$tools/finish-change.sh" tools/; echo 'exit 0' > tools/check-before-push.sh
echo '<Identity Name="eve" Version="1.0.0.0" />' > eve-interface/Package.appxmanifest
echo 'new("Memory",' > eve-interface/Deploy/SubjectIcons.cs
printf '# Changelog\n\n### 2026-01-01 · Build 1.0.0.0 · First\n\nFirst.\n' > eve-documentation/CHANGELOG.md
echo ignored.txt > .gitignore
git add -A; git commit -qm first; git push -q "$work/origin.git" main

failures=0
# check <what it covers> <the new files that reach GitHub, or stopped> <what is done in the folder first> [each new file named]
check() {
  local covers="$1" expected="$2" before="$3" got said; shift 3
  cd "$work"; rm -rf change; git clone -q "$work/origin.git" "$work/change"; cd "$work/change"
  git push -q origin --delete 202601010000 2>/dev/null || true
  git checkout -q -b 202601010000
  echo '// changed' >> eve-interface/Deploy/SubjectIcons.cs
  eval "$before"
  local head; head=$(git rev-parse HEAD)
  if said=$(PATH="$work/bin:$PATH" bash tools/finish-change.sh q-12ab34cd56 "Memory: Lists Are Whole" "Lists are whole." "$@" 2>&1); then
    got=$(git --git-dir="$work/origin.git" log --no-renames --diff-filter=A --name-only --format= main..202601010000 | sort | xargs)
  elif [ "$(git rev-parse HEAD)" = "$head" ] && ! git ls-remote --exit-code --heads origin 202601010000 >/dev/null; then got=stopped
  else got="stopped after a commit or a push"; fi
  if [ "$got" = "$expected" ]; then echo "passed: $covers"; else echo "FAILED: $covers: got '$got', not '$expected': $said"; failures=$((failures + 1)); fi
}

check "a change to files already there goes in" "" true
check "a stray note stops it" stopped 'echo private > notes.md'
check "a stray note a run staged itself stops it" stopped 'echo private > notes.md; git add notes.md'
check "a stray note in a commit since taken out stops it" stopped 'echo private > notes.md; git add notes.md; git commit -qm a; git rm -q notes.md; git commit -qm b'
check "a new file that is named goes in" "tools/new one.sh" 'echo new > "tools/new one.sh"' "tools/new one.sh"
check "a stray note beside a named file stops it" stopped 'echo new > tools/new.sh; echo private > notes.md' tools/new.sh
check "a name that only holds the note's name does not let it in" stopped 'echo new > a-notes.md; echo private > notes.md' a-notes.md
check "a named file that is not there stops it" stopped true tools/gone.sh
check "what git ignores does not stop it" "" 'echo private > ignored.txt'

[ "$failures" -eq 0 ] || exit 1
