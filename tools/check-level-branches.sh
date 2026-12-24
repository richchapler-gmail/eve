#!/usr/bin/env bash
# Plays level-branches.sh, and the joining it does, on a small repository of its own against a stand-in for GitHub's answers, so each rule of the line to go live is tried
# before a push rather than on main. Usage: check-level-branches.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"
export GIT_CONFIG_GLOBAL="$work/gitconfig" GIT_CONFIG_SYSTEM=/dev/null
git config --global user.name check
git config --global user.email check@example.com
git config --global init.defaultBranch main

# The stand-in gh answers a question from one file, run through the caller's own --jq, and writes down what it is asked to change.
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
if [ "$2" = -X ]; then echo "$*" >> "$ANSWERS/changed"; exit 0; fi
case "$2" in
  # A later answer, deploy.next, takes the first one's place once that is given, as GitHub's list fills in.
  */deploy-eve.yml/*) file=deploy; if [ -e "$ANSWERS/deploy.next" ]; then jq -r "$4" "$ANSWERS/deploy.json"; mv "$ANSWERS/deploy.next" "$ANSWERS/deploy.json"; exit; fi ;;
  */check-runs*) file=checks.$(basename "$(dirname "$2")") ;;
  */status) file=status.$(basename "$(dirname "$2")") ;;
  */pulls\?*) file=pulls ;;
  */pulls/*) file=pull.$(basename "$2") ;;
esac
if [ ! -e "$ANSWERS/$file.json" ]; then
  case "$file" in checks.*) jq -r "$4" <<< '{"check_runs":[]}'; exit ;; status.*) jq -r "$4" <<< '{"statuses":[]}'; exit ;; *) exit 1 ;; esac
fi
jq -r "$4" "$ANSWERS/$file.json"
GH
chmod +x "$work/bin/gh"

manifest=eve-interface/Package.appxmanifest
changelog=eve-documentation/CHANGELOG.md
in_seed() { git -C "$work/seed" "$@"; }
# commit <branch> <build> <file> <its words> <minutes ago>: one change as a worker pushes it, with its build number and its changelog entry.
commit() {
  in_seed checkout --quiet "$1" 2>/dev/null || in_seed checkout --quiet -b "$1" "$start"
  echo "<Identity Version=\"1.2026.1224.$2\" />" > "$work/seed/$manifest"
  { echo "# Changelog"; echo; echo "### $1"; echo; tail -n +3 "$work/seed/$changelog"; } > "$work/entry"; cp "$work/entry" "$work/seed/$changelog"
  mkdir -p "$(dirname "$work/seed/$3")"; echo "$4" > "$work/seed/$3"
  in_seed add -A
  GIT_COMMITTER_DATE="$(date -d "${5:-90} minutes ago" -R)" in_seed commit --quiet -m "$1" -m "About: Queue"
  in_seed push --quiet origin "$1"
}
tip() { git -C "$work/origin" rev-parse "$1"; }
# pull <number> <branch>: one set to merge itself, in conflict with main as every branch is after a merge.
pull() {
  jq -n --argjson number "$1" --arg ref "$2" --arg sha "$(tip "$2")" \
    '{number: $number, state: "open", draft: false, auto_merge: {}, base: {ref: "main"}, title: "A change (build 1.2026.1224.1)", mergeable: false, head: {ref: $ref, sha: $sha, repo: {full_name: "owner/repository"}}}' > "$work/answers/pull.$1.json"
  jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"
}
deploy() { jq -n --arg status "$1" --arg conclusion "$2" --arg sha "$3" '{workflow_runs: [{status: $status, conclusion: $conclusion, head_sha: $sha}]}' > "$work/answers/deploy.json"; }
failed_check() { echo "{\"check_runs\":[{\"name\":\"$2\",\"conclusion\":\"failure\"}]}" > "$work/answers/checks.$(tip "$1").json"; }

# main live at build 3, and two finished branches cut before it, so each conflicts with main on its build number alone.
answers() {
  rm -rf "$work/answers" "$work/origin" "$work/seed" "$work/clone"; mkdir "$work/answers"
  git init --quiet --bare "$work/origin"
  git clone --quiet "$work/origin" "$work/seed" 2>/dev/null
  mkdir -p "$work/seed/eve-interface" "$work/seed/eve-documentation" "$work/seed/tools"
  echo "$changelog merge=union" > "$work/seed/.gitattributes"
  cp "$tools/level-branches.sh" "$tools/join-branches.sh" "$work/seed/tools/"
  echo '<Identity Version="1.2026.1224.0" />' > "$work/seed/$manifest"
  printf '# Changelog\n\n### first\n\nWords.\n' > "$work/seed/$changelog"
  in_seed checkout --quiet -B main; in_seed add -A; in_seed commit --quiet -m first; in_seed push --quiet origin main
  start=$(in_seed rev-parse HEAD)
  commit first-branch 1 first.txt one
  commit second-branch 2 second.txt two
  commit main 3 main.txt three
  pull 7 first-branch; pull 12 second-branch
  deploy completed success "$(tip main)"
}
failures=0
# check <what it covers> <words the script must say> <the branches it moves, or nothing> [one pull request's number] [the numbers to join] [failed, when the run is to fail]
check() {
  local said leveled="" branch
  rm -rf "$work/clone"; git clone --quiet "$work/origin" "$work/clone"
  git -C "$work/origin" for-each-ref --format='%(refname:short) %(objectname)' refs/heads > "$work/before"
  said=$(cd "$work/clone" && ANSWERS="$work/answers" PATH="$work/bin:$PATH" LOOK_AT_MERGEABLE_SECONDS=0 LOOK_AT_MAIN_SECONDS=0.2 bash tools/level-branches.sh owner/repository "${4:-}" "${5:-}" 2>&1) || said="$said (failed)"
  while read -r branch commit; do [ "$(tip "$branch")" = "$commit" ] || leveled="$leveled${leveled:+ }$branch"; done < "$work/before"
  if [[ "$said" == *"$2"* && ("$said" == *"(failed)" && -n "${6:-}" || "$said" != *"(failed)" && -z "${6:-}") && "$leveled" == "$3" ]]; then echo "passed: $1"; else echo "FAILED: $1: leveled \"$leveled\", said: $said"; failures=$((failures + 1)); fi
}

expect() { if [ "$2" = "$3" ]; then echo "passed: $1"; else echo "FAILED: $1: \"$2\", not \"$3\""; failures=$((failures + 1)); fi; }

answers; check "the lowest number alone moves up" "#7 first-branch: leveled with main" first-branch
git -C "$work/origin" show "first-branch:$manifest" | grep -q 'Version="1.2026.1224.[0-3]"' && { echo "FAILED: the build was not restamped"; failures=$((failures + 1)); }
[ "$(git -C "$work/origin" show "first-branch:$changelog" | grep -c '^### ')" = 3 ] || { echo "FAILED: a changelog entry was lost"; failures=$((failures + 1)); }
[ "$(grep -o '[a-z-]*.yml/dispatches' "$work/answers/changed" | paste -sd' ')" = "build-and-test.yml/dispatches deploy-eve.yml/dispatches" ] || { echo "FAILED: its build and its try were not both started"; failures=$((failures + 1)); }
pull 7 first-branch; check "the next waits while one is on its way" "on its way, so the rest wait" ""
failed_check first-branch build-and-test; check "one that failed once leveled steps out and the next moves up" "#12 second-branch: leveled" second-branch
answers; deploy in_progress "" "$(tip main)"; check "nobody moves up while main deploys" "main is still deploying" ""
answers; deploy completed failure "$(tip main)"; check "nobody moves up after a failed deploy" "ended failure" ""
check "one named by number moves up all the same, to fix main" "#12 second-branch: leveled" second-branch 12

# A merge GitHub started nothing for: main's newest commit is 90 minutes old unless it says otherwise.
started() { grep -oE '[a-z-]*.yml/dispatches -f ref=main' "$work/answers/changed" 2>/dev/null | cut -d/ -f1 | paste -sd' '; }
marked_started() { jq -n --arg at "$(date -u -d "$1 minutes ago" +%FT%TZ)" '{statuses: [{context: "started-by-the-line", state: "success", created_at: $at}]}' > "$work/answers/status.$(tip main).json"; }
answers; deploy completed success "$start"; check "a change on main that nothing deploys is deployed by the line" "so the line started it" ""
expect "its build and its deploy are both started, once" "$(started)" "build-and-test.yml deploy-eve.yml"
expect "its commit is marked as started" "$(grep -c "statuses/$(tip main) .*context=started-by-the-line" "$work/answers/changed")" 1
answers; deploy completed success "$start"; marked_started 2; check "one already started is not started again" "has not started yet" ""; expect "nothing is started twice" "$(started)" ""
answers; deploy completed success "$start"; marked_started 11; check "one started ten minutes ago that never showed fails the run" "is not live" "" "" "" failed
answers; echo '[]' > "$work/answers/pulls.json"; deploy completed success "$start"; check "it is deployed with nobody behind it in the line" "so the line started it" ""
answers; deploy completed failure "$start"; check "a fix that nothing deploys after a failed deploy is deployed too" "so the line started it" ""
answers; commit main 4 main.txt four 1; deploy in_progress "" "$(tip main)"; mv "$work/answers/deploy.json" "$work/answers/deploy.next"; deploy completed success "$start"
check "one just merged is given its three minutes, and GitHub's own run is left to it" "main is still deploying" ""; expect "a run only slow to show is not started twice" "$(started)" ""
answers; live=$(tip main); in_seed checkout --quiet main; echo more > "$work/seed/README.md"; in_seed add -A; in_seed commit --quiet -m notes; in_seed push --quiet origin main
deploy completed success "$live"; check "a merge of notes alone, which deploys nothing, holds nobody" "#7 first-branch: leveled" first-branch
answers; rm "$work/answers/deploy.json"; check "a deploy GitHub does not answer about is never read as done" "could not be read" ""
answers; failed_check first-branch deploy-evetest; check "one that failed its try is stepped over" "failed deploy-evetest" second-branch
answers; echo '{"statuses":[{"context":"tried-on-test","state":"failure"}]}' > "$work/answers/status.$(tip first-branch).json"; check "one marked failed on the test copy is stepped over" "failed tried-on-test" second-branch
answers; failed_check first-branch level-branches; check "this workflow's own failure holds no change back" "#7 first-branch: leveled" first-branch
answers; commit first-branch 1 main.txt other; pull 7 first-branch; check "one in conflict beyond its build number is left for its run" "conflicts beyond the version" second-branch
answers; in_seed checkout --quiet first-branch; in_seed merge --quiet -X ours -m level main > /dev/null 2>&1; GIT_COMMITTER_DATE="$(date -d '50 minutes ago' -R)" in_seed commit --quiet --amend --no-edit; in_seed push --quiet origin first-branch
pull 7 first-branch; check "one that never finishes is passed over after 45 minutes" "passed over, not merged after 50 minutes" second-branch
answers; echo '[]' > "$work/answers/pulls.json"; check "nobody set to merge itself levels nobody" "Nobody is set" ""

# Joining: a change is finished once its build has passed, and a joined branch is judged by its own marks.
marked() { jq -n --arg names "${*:2}" '{statuses: ($names | split(" ") | map({context: ., state: "success"}))}' > "$work/answers/status.$1.json"; }
finished() { marked "$(tip "$1")" build-and-test; }
joined() { git -C "$work/origin" for-each-ref --sort=-committerdate --format='%(refname:short)' 'refs/heads/20*-joined' | head -1; }
# Two joined branches of one minute share a name, so the one there is set back a minute before the next is made.
set_back() { local name; name=$(joined); git -C "$work/origin" branch -m "$name" "200001010000-$1-joined" 2>/dev/null; }
both() { answers; finished first-branch; finished second-branch; }

both; check "two finished changes that keep apart are joined into one try" "2 changes joined" ""
expect "a joined branch is a commit a change, in order, each with its number" "$(git -C "$work/origin" log --format=%s main.."$(joined)" | grep -oE '#[0-9]+' | paste -sd' ')" "#12 #7"
expect "only its last commit moves the build number, so it is one build" "$(git -C "$work/origin" log --format=%s main.."$(joined)" -- $manifest | grep -oE '#[0-9]+')" "#12"
expect "it keeps every change's changelog entry" "$(git -C "$work/origin" show "$(joined):$changelog" | grep -c '^### ')" 4
expect "each says what it is about, for its icon in What's New" "$(git -C "$work/origin" log --format=%b main.."$(joined)" | grep -c '^About: Queue$')" 2
expect "its build and its try are both started" "$(grep -o '[a-z-]*.yml/dispatches -f ref=20[0-9]*-joined' "$work/answers/changed" | cut -d/ -f1 | paste -sd' ')" "build-and-test.yml deploy-eve.yml"
check "nobody moves while a joined branch is on its way" "on its way, so the rest wait" ""
tried=$(tip "$(joined)"); marked "$tried" build-and-test; check "one built and not yet tried is not moved to main" "on its way" ""
marked "$tried" build-and-test tried-on-test; check "one that passed both goes live" "#12: live with" main
expect "main is the very commit that was tried" "$(tip main)" "$tried"
expect "main's build and deploy are started and each pull request is closed" "$(grep -oE '[a-z-]*.yml/dispatches -f ref=main|pulls/[0-9]+ -f state=closed' "$work/answers/changed" | paste -sd,)" \
  "build-and-test.yml/dispatches -f ref=main,deploy-eve.yml/dispatches -f ref=main,pulls/7 -f state=closed,pulls/12 -f state=closed"

both; check "two are joined, for main to refuse" "2 changes joined" ""; marked "$(tip "$(joined)")" build-and-test tried-on-test
printf '#!/bin/sh\ncat | grep -q refs/heads/main && exit 1; exit 0\n' > "$work/origin/hooks/pre-receive"; chmod +x "$work/origin/hooks/pre-receive"
check "one main refuses says so and fails the run" "main refused it, so changes go one at a time for a day" "" "" "" failed
expect "the refusal is marked on it" "$(grep -c 'context=moved-to-main' "$work/answers/changed")" 1
echo '{"statuses":[{"context":"moved-to-main","state":"failure"}]}' > "$work/answers/status.$(tip "$(joined)").json"; check "after a refusal changes go one at a time" "#7 first-branch: leveled" first-branch

both; commit third-branch 4 third.txt three; commit fourth-branch 5 fourth.txt four; pull 13 third-branch; pull 14 fourth-branch; finished third-branch; finished fourth-branch
check "four are joined" "4 changes joined" ""
failed_check "$(joined)" build-and-test; set_back a
check "a group that failed is split, its first half tried" "so half of them are tried" ""
expect "the first half is the two at the front" "$(git -C "$work/origin" log --format=%s main.."$(git -C "$work/origin" for-each-ref --format='%(refname:short)' 'refs/heads/2026*-joined' 'refs/heads/2027*-joined' | head -1)" | grep -oE '#[0-9]+' | paste -sd' ')" "#12 #7"
both; check "two are joined, to fail" "2 changes joined" ""; failed_check "$(joined)" deploy-evetest
check "a pair that failed is tried one at a time" "#7 first-branch: leveled" first-branch

both; check "two are joined, one of them to change" "2 changes joined" ""; set_back b
commit second-branch 6 second.txt better; pull 12 second-branch; marked "$(tip 200001010000-b-joined)" build-and-test tried-on-test
check "a group is let go when a change in it was pushed to again" "#12 has changed since it was joined" first-branch
both; check "two are joined, main to move" "2 changes joined" ""; marked "$(tip "$(joined)")" build-and-test tried-on-test; set_back c
commit main 7 more.txt more; deploy completed success "$(tip main)"; check "one tried on a main that has moved is not moved to it, but joined again" "2 changes joined" ""

answers; finished first-branch; check "a change whose build has not passed is not joined" "#7 first-branch: leveled" first-branch
both; commit second-branch 2 first.txt two; pull 12 second-branch; finished second-branch; check "two that change one file are not joined" "changes a file another one does" first-branch
both; commit second-branch 2 eve-interface/Deploy/EveOAuth.cs two; pull 12 second-branch; finished second-branch; check "sign-in goes alone" "#12 second-branch: not joined, sign-in" first-branch
both; commit second-branch 2 eve-interface/Deploy/eve-graph-schema.kql ".create-merge table Turns (Person: string)"; pull 12 second-branch; finished second-branch; check "a table's columns go alone" "not joined, a table's columns" first-branch
both; commit first-branch 1 tools/hearth/setup.ps1 one; pull 7 first-branch; finished first-branch; check "Hearth at the front goes alone" "#7 first-branch: goes alone, Hearth" first-branch
both; jq '.body = "⚠️ Big change. It could break."' "$work/answers/pull.12.json" > "$work/entry"; cp "$work/entry" "$work/answers/pull.12.json"; check "a big change goes alone" "not joined, a big change" first-branch
# Two that change one file and still merge: joined only when named together.
both; for branch in first-branch second-branch; do commit $branch 1 $branch.txt x; done
in_seed checkout --quiet main; seq 1 20 > "$work/seed/shared.txt"; in_seed add -A; in_seed commit --quiet -m shared; in_seed push --quiet origin main; start=$(in_seed rev-parse HEAD); deploy completed success "$(tip main)"
for change in "21 top 1" "22 end 20"; do
  read -r number branch line <<< "$change"; in_seed checkout --quiet -B "$branch" "$start"; sed -i "${line}s/.*/$branch/" "$work/seed/shared.txt"; in_seed commit --quiet -am "$branch"; in_seed push --quiet origin "$branch"
  rm -f "$work/answers/pull.7.json" "$work/answers/pull.12.json"; commit main 8 main.txt "$branch"; pull "$number" "$branch"; finished "$branch"
done; deploy completed success "$(tip main)"
check "two that meet in a file are joined when named together" "2 changes joined" "" "" "21 22"

# The words that make GitHub start nothing are caught on the branch, before they are main's.
words() { in_seed checkout --quiet -B words "$start"; for said in "$@"; do in_seed commit --quiet --allow-empty -m "$said"; done; (cd "$work/seed" && bash "$tools/check-skip-marks.sh" "$start" > "$work/entry" 2>&1) && echo clean || grep -c '^[0-9a-f]\{7,\} ' "$work/entry"; }
expect "clean words pass" "$(words "one" "skip the CI talk")" clean
expect "a mark in a title or beneath it is found" "$(words "one [skip ci]" "two" $'three\n\nskip-checks: true' "four [Actions Skip]")" 3

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
