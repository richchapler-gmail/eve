#!/usr/bin/env bash
# Plays open-proposed-changes.sh in a throwaway repository with the real eve-deploy, since what it opens is words nobody has read, put on a public branch.
# Usage: check-open-proposed-changes.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
dotnet publish "$tools/../eve-deploy/eve-deploy.csproj" -c Debug -o "$work/deploy" -nologo -v q >/dev/null
export GIT_CONFIG_GLOBAL="$work/gitconfig" GIT_CONFIG_NOSYSTEM=1 ASKED="$work/asked"
git config --global user.name check; git config --global user.email check@example.com; git config --global init.defaultBranch main

# GitHub is stood in for by a gh that writes down what it is asked and knows one change as opened before.
mkdir "$work/bin" "$work/changes"; touch "$ASKED"
printf '#!/usr/bin/env bash\necho "$*" >> "$ASKED"\ncase "$*" in *title=*) echo 1 ;; *state=all*) echo "Written by the worker, change %032d." ;; esac\n' 9 > "$work/bin/gh"; chmod +x "$work/bin/gh"
git init -q --bare "$work/origin.git"
git clone -q "$work/origin.git" "$work/checkout" 2>/dev/null; cd "$work/checkout"
mkdir -p tools eve-interface/Deploy eve-documentation eve-functions/Functions eve-tests
cp "$tools"/{finish-change,open-proposed-changes}.sh tools/; echo 'echo "never run on what nobody has read"; exit 1' > tools/check-before-push.sh
echo '<Identity Name="eve" Version="1.0.0.0" />' > eve-interface/Package.appxmanifest
echo 'new("Memory",' > eve-interface/Deploy/SubjectIcons.cs
printf '# Changelog\n\n### 2026-01-01 · Build 1.0.0.0 · First\n\nFirst.\n' > eve-documentation/CHANGELOG.md
printf 'one\r\nopen();\r\n' > eve-functions/Functions/Door.cs; echo end > eve-tests/DoorTests.cs; echo guard > eve-functions/Functions/CheckAdmin.cs
git add -A; git commit -qm first; git push -q origin main

# change <number> <path> <find> <replace>
change() {
  jq -n --arg path "$2" --arg find "$3" --arg replace "$4" '{itemId: "q-12ab34cd56", title: "Memory: Doors Shut", said: "The door shuts; $(touch ran) `touch ran`.",
    edits: [{path: $path, find: $find, replace: $replace}, {path: "eve-tests/DoorTests.cs", find: "end", replace: "shuts"}]}' > "$work/changes/$(printf %032d "$1").json"
}
change 1 eve-functions/Functions/Door.cs 'open();' 'shut(); // $(touch ran)'
change 2 eve-functions/Functions/Door.cs 'open();' 'lock();'
change 3 eve-functions/Functions/CheckAdmin.cs guard 'nobody'
change 9 eve-functions/Functions/Door.cs 'open();' 'again();'
PATH="$work/bin:$PATH" bash tools/open-proposed-changes.sh "$work/changes" "$work/deploy" > "$work/said" 2>&1 || { cat "$work/said"; echo "FAILED: it stopped"; exit 1; }

failures=0
expect() { if [ "$2" = "$3" ]; then echo "passed: $1"; else echo "FAILED: $1: got '$2', not '$3'"; failures=$((failures + 1)); fi; }
branches=$(git --git-dir="$work/origin.git" for-each-ref --format='%(refname:short)' refs/heads | grep -E '^[0-9]{12}$' | sort)
expect "two that fit are two branches" "$(wc -l <<< "$branches")" 2
expect "each holds its own change, line ends kept" "$(for b in $branches; do git --git-dir="$work/origin.git" show "$b:eve-functions/Functions/Door.cs" | sed -n 2p | cut -c1-6; done | sort | xargs)" "lock() shut()"
expect "a file with a carriage return keeps it" "$(git --git-dir="$work/origin.git" show "$(head -1 <<< "$branches"):eve-functions/Functions/Door.cs" | grep -c $'\r')" 2
expect "each opens as a draft that names its change" "$(grep -c 'draft=true' "$ASKED") $(grep -oE 'change 0{31}[0-9]' "$ASKED" | sort -u | xargs)" "2 change 00000000000000000000000000000001 change 00000000000000000000000000000002"
expect "each one's build is started" "$(grep -c 'build-and-test.yml/dispatches' "$ASKED")" 2
expect "who is an admin is not changed" "$(grep -c 'not yours to change' "$work/said")" 1
expect "nothing it says is run" "$(find "$work" -name ran | wc -l)" 0
expect "main stands as it was" "$(git --git-dir="$work/origin.git" show main:eve-functions/Functions/Door.cs | grep -c open)" 1
[ "$failures" -eq 0 ] || { cat "$work/said"; exit 1; }
