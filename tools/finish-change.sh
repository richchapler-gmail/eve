#!/usr/bin/env bash
# Finishes a developer's change: main brought in, the build stamped, the changelog written, every check run, then one push and one pull request.
# Usage: finish-change.sh <queue item> "<Area>: <Title>" "<what eve does now, in one to three sentences>" [each new file, by its path from the root]
# Run again after a stop, it goes on from where it is and writes no second entry.
# EVE_DRAFT=<id> is for a change nobody has read, opened by GitHub itself: nothing of it is run here, where a token can write, and it opens as a draft that
# names the id, so it stands in no line. GitHub's build and test, which can write nothing, is what runs it.
set -euo pipefail
cd "$(dirname "$0")/.."

item=${1:-} title=${2:-} said=${3:-}
stop() { echo "finish-change: $*"; exit 1; }
[[ $item =~ ^q-[0-9a-f]{4,32}$ ]] || stop "the first word is the queue item, such as q-12ab34cd56"
[[ $title =~ ^[A-Z][A-Za-z\ \']*:\ .+ ]] || stop "the title is an area, a colon and a few words, such as \"Memory: Lists Are Whole\""
[ -n "$said" ] || stop "say in one to three sentences what eve does now"
area=${title%%:*}
grep -q "new(\"$area\"," eve-interface/Deploy/SubjectIcons.cs || stop "$area is not an area; they are in eve-interface/Deploy/SubjectIcons.cs"
branch=$(git branch --show-current)
[[ $branch =~ ^[0-9]{12}$ ]] || stop "you are not on a change's own branch; run tools/start-change.sh first"

manifest=eve-interface/Package.appxmanifest
changelog=eve-documentation/CHANGELOG.md
build="1.$(TZ=America/Chicago date +%Y.%-m%d.)$((10#$(TZ=America/Chicago date +%H%M)))"

# The repository is public and a push can't be taken back, so a new file goes in only when it is named; one an earlier commit here added counts too.
git config core.quotePath false
git fetch --quiet origin main
shift 3
given=("$@")
for file in ${given[@]+"${given[@]}"}; do [ -f "$file" ] || stop "$file is named as a new file and is not there"; done
unnamed=$({ git ls-files --others --exclude-standard
    git diff --cached --no-renames --name-only --diff-filter=A HEAD
    git log --no-renames --name-only --diff-filter=A --format= origin/main..HEAD; } | sort -u \
    | grep -vxF -f <(printf '%s\n' ${given[@]+"${given[@]}"} | grep . || echo /) || true)
[ -z "$unnamed" ] || stop "new files nobody named, so nothing was committed or pushed:
$unnamed
Name each that is part of the change after the three words, by its path; move notes and saved answers out of the repository, and out of any commit that holds them"
[ ${#given[@]} -eq 0 ] || git add -- "${given[@]}"

commit() { git add -u; git diff --cached --quiet || git commit --quiet -m "$1" -m "About: $area"; }
commit "$title"
[ -n "$(git diff --name-only origin/main...HEAD)" ] || stop "nothing is changed"

if ! git merge --quiet --no-edit origin/main >/dev/null 2>&1; then
    others=$(git diff --name-only --diff-filter=U | grep -vxF "$manifest" || true)
    [ -z "$others" ] || { git merge --abort; stop "main changed the same lines in: $(echo $others). Merge origin/main by hand, keep both sides, commit, and run this again"; }
    # The build number alone is in both, and it is stamped anew just below.
    git checkout --quiet --theirs "$manifest"
    git add "$manifest"
    git commit --quiet --no-edit
fi

python3 - "$manifest" "$changelog" "$build" "$item" "$title" "$said" "$(git diff --numstat origin/main...HEAD -- '*.cs' '*.js' '*.html' '*.sh' '*.py' ':!eve-tests' | awk '{ n += $1 - $2 } END { print n + 0 }')" <<'PYTHON'
import datetime, re, subprocess, sys, zoneinfo
manifest, changelog, build, item, title, said, lines = sys.argv[1:]

def read(path):
    with open(path, encoding="utf-8", newline="") as file: return file.read()

def write(path, text):
    with open(path, "w", encoding="utf-8", newline="") as file: file.write(text)

text = read(manifest)
write(manifest, re.sub(r'(<Identity\b[^>]*?\bVersion=")[^"]*', lambda found: found[1] + build, text, count=1))

text = read(changelog)
newline = "\r\n" if "\r\n" in text else "\n"
known = subprocess.run(["git", "show", f"origin/main:{changelog}"], check=True, capture_output=True, encoding="utf-8").stdout
headings = [line.strip() for line in text.splitlines() if line.startswith("### ")]
mine = [line for line in headings if line not in known]
today = datetime.datetime.now(zoneinfo.ZoneInfo("America/Chicago")).strftime("%Y-%m-%d")
heading = f"### {today} · Build {build} · {title}"
if mine:
    write(changelog, text.replace(mine[0], heading, 1))
else:
    entry = [heading, "", f"Queue item {item}. {said}", f"Substrate: Azure unchanged; Data Explorer unchanged; code about {lines} lines more; tests as the pull request lists.", "", ""]
    at = text.index("### ")
    write(changelog, text[:at] + newline.join(entry) + text[at:])
PYTHON

[ -n "${EVE_DRAFT:-}" ] || bash tools/check-before-push.sh || stop "a check failed, named above; nothing was pushed"
commit "$title (build $build)"
git push --quiet origin "$branch"

body=$(printf '%s\n\nQueue item %s.\n\n- [x] tools/check-before-push.sh clean\n- [ ] GitHub build and test\n- [ ] Tried on a test copy\n- [ ] Live, with no errors in Logs since\n' "$said" "$item")
draft=()
if [ -n "${EVE_DRAFT:-}" ]; then draft=(-F draft=true); body+=$'\n\n'"Written by the worker, change $EVE_DRAFT. Nobody has read it yet."; fi
number=$(gh api "repos/{owner}/{repo}/pulls?state=open&per_page=100" --jq ".[] | select(.head.ref == \"$branch\") | .number")
if [ -n "$number" ]; then
    gh api -X PATCH "repos/{owner}/{repo}/pulls/$number" -f title="$title (build $build)" >/dev/null
else
    number=$(gh api "repos/{owner}/{repo}/pulls" -f title="$title (build $build)" -f head="$branch" -f base=main -f body="$body" "${draft[@]}" --jq .number)
fi
echo "finish-change: #$number is open at $(git rev-parse --short HEAD), build $build"
