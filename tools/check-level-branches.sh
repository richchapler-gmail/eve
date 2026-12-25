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
if [ "$2" = -X ]; then echo "$*" >> "$ANSWERS/changed"; if [ -e "$ANSWERS/refused" ] && [[ "$*" == *"$(cat "$ANSWERS/refused")"* ]]; then exit 1; fi; exit 0; fi
case "$2" in
  */deploy-eve.yml/runs\?branch=20*|*/deploy-eve.yml/runs\?branch=*-branch*) file=tries ;;
  # A later answer, deploy.next, takes the first one's place once that is given, as GitHub's list fills in.
  # Main's own runs of one commit, the later answer taking the first one's place once that is given.
  */runs\?branch=main\&head_sha=*) file=main.$(basename "$(dirname "$2")" .yml); if [ -e "$ANSWERS/$file.next" ]; then jq -r "$4" "$ANSWERS/$file.json"; mv "$ANSWERS/$file.next" "$ANSWERS/$file.json"; if [ -e "$ANSWERS/$file.last" ]; then mv "$ANSWERS/$file.last" "$ANSWERS/$file.next"; fi; exit; fi ;;
  */deploy-eve.yml/*) file=deploy; if [ -e "$ANSWERS/deploy.next" ]; then jq -r "$4" "$ANSWERS/deploy.json"; mv "$ANSWERS/deploy.next" "$ANSWERS/deploy.json"; exit; fi ;;
  */check-runs*) file=checks.$(basename "$(dirname "$2")") ;;
  */status) file=status.$(basename "$(dirname "$2")") ;;
  # Every pull request's comments in one answer, as GitHub gives them for the whole repository.
  */issues/comments\?*) echo "$2" >> "$ANSWERS/comments.asked"; [ ! -e "$ANSWERS/comments.refused" ] || exit 1
    for said in "$ANSWERS"/comments.*.json; do [ ! -e "$said" ] || jq --arg number "$(basename "$said" .json | cut -d. -f2)" '.[] + {issue_url: "https://api.github.com/repos/owner/repository/issues/\($number)"}' "$said"; done | jq -rs "$4"; exit ;;
  */pulls\?*) file=pulls ;;
  */pulls/*) file=pull.$(basename "$2") ;;
esac
if [ ! -e "$ANSWERS/$file.json" ]; then
  case "$file" in checks.*) jq -r "$4" <<< '{"check_runs":[]}'; exit ;; tries) exit ;; status.*) jq -r "$4" <<< '{"statuses":[]}'; exit ;; *) exit 1 ;; esac
fi
jq -r "$4" "$ANSWERS/$file.json"
GH
# Each joined branch is named for its minute, so every look at the clock for a name is a minute later, and no case waits for the real one.
cat > "$work/bin/date" <<DATE
#!/usr/bin/env bash
if [ "\$1" = +%Y%m%d%H%M ]; then
  minutes=\$(( \$(cat "$work/minutes" 2>/dev/null || echo 0) + 1 )); echo "\$minutes" > "$work/minutes"
  exec $(command -v date) -d "\$minutes minutes" "\$@"
fi
exec $(command -v date) "\$@"
DATE
chmod +x "$work/bin/gh" "$work/bin/date"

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
# pull <number> <branch>: one set to merge itself and approved by eve as it stands, in conflict with main as every branch is after a merge.
pull() { pushed "$1" "$2"; said "$1" "Approved by eve: $(tip "$2"), read whole"; }
# said <number> <words> [who]: the comments on a pull request, the last as given; it is the owner's unless it says whose.
said() { jq -n --arg words "$2" --arg who "${3:-OWNER}" --slurpfile before <(cat "$work/answers/comments.$1.json" 2>/dev/null || echo '[]') '$before[0] + [{author_association: $who, body: $words}]' > "$work/entry"; cp "$work/entry" "$work/answers/comments.$1.json"; }
# pushed <number> <branch>: the same without a word from eve, as a worker's push leaves it.
pushed() {
  jq -n --argjson number "$1" --arg ref "$2" --arg sha "$(tip "$2")" \
    '{number: $number, state: "open", draft: false, auto_merge: {}, created_at: "2026-12-24T0\($number % 10):00:00Z", base: {ref: "main"}, title: "A change (build 1.2026.1224.1)", mergeable: false, head: {ref: $ref, sha: $sha, repo: {full_name: "owner/repository"}}}' > "$work/answers/pull.$1.json"
  jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"
}
deploy() { jq -n --arg status "$1" --arg conclusion "$2" --arg sha "$3" '{workflow_runs: [{status: $status, conclusion: $conclusion, head_sha: $sha}]}' > "$work/answers/deploy.json"; }
# mains <workflow> <status> <conclusion> <attempt> [next, when it is the later answer]: main's own run of the commit just put live.
mains() { jq -n --arg status "$2" --arg conclusion "$3" --argjson attempt "$4" '{workflow_runs: [{id: 99, status: $status, conclusion: $conclusion, run_attempt: $attempt}]}' > "$work/answers/main.$1.${5:-json}"; }
failed_check() { echo "{\"check_runs\":[{\"name\":\"$2\",\"conclusion\":\"failure\"}]}" > "$work/answers/checks.$(tip "$1").json"; }

# main live at build 3, and two finished branches cut before it, so each conflicts with main on its build number alone.
answers() {
  rm -rf "$work/answers" "$work/origin" "$work/seed" "$work/clone"; mkdir "$work/answers"
  git init --quiet --bare "$work/origin"
  git clone --quiet "$work/origin" "$work/seed" 2>/dev/null
  mkdir -p "$work/seed/eve-interface" "$work/seed/eve-documentation" "$work/seed/tools"
  echo "$changelog merge=union" > "$work/seed/.gitattributes"
  cp "$tools/level-branches.sh" "$tools/join-branches.sh" "$tools/join-changelog.py" "$work/seed/tools/"
  echo '<Identity Version="1.2026.1224.0" />' > "$work/seed/$manifest"
  printf '# Changelog\n\n### first\n\nWords.\n' > "$work/seed/$changelog"
  in_seed checkout --quiet -B main; in_seed add -A; in_seed commit --quiet -m first; in_seed push --quiet origin main
  start=$(in_seed rev-parse HEAD)
  commit first-branch 1 first.txt one
  commit second-branch 2 second.txt two
  commit main 3 main.txt three
  pull 7 first-branch; pull 12 second-branch
  deploy completed success "$(tip main)"
  mains deploy-eve completed success 1; mains build-and-test completed success 1
}
failures=0
expect() { if [ "$2" = "$3" ]; then echo "passed: $1"; else echo "FAILED: $1: \"$2\", not \"$3\""; failures=$((failures + 1)); fi; }
# check <what it covers> <words the script must say> <the branches it moves, or nothing> [one pull request's number] [the numbers to join] [failed, when the run is to fail]
check() {
  local said leveled="" branch
  rm -rf "$work/clone"; git clone --quiet "$work/origin" "$work/clone"
  git -C "$work/origin" for-each-ref --format='%(refname:short) %(objectname)' refs/heads > "$work/before"
  said=$(cd "$work/clone" && ANSWERS="$work/answers" PATH="$work/bin:$PATH" LOOK_AT_MERGEABLE_SECONDS=0 LOOK_AT_MAIN_SECONDS=0.2 LOOK_AT_RULE_SECONDS=0 bash tools/level-branches.sh owner/repository "${4:-}" "${5:-}" 2>&1) || said="$said (failed)"
  while read -r branch commit; do [ "$(tip "$branch")" = "$commit" ] || leveled="$leveled${leveled:+ }$branch"; done < "$work/before"
  if [[ "$said" == *"$2"* && ("$said" == *"(failed)" && -n "${6:-}" || "$said" != *"(failed)" && -z "${6:-}") && "$leveled" == "$3" ]]; then echo "passed: $1"; else echo "FAILED: $1: leveled \"$leveled\", said: $said"; failures=$((failures + 1)); fi
}

# A finished change needs no try of its own first; a workflow's change is the one that keeps its own branch, since GitHub refuses it on a new one.
joined() { git -C "$work/origin" for-each-ref --sort=-committerdate --format='%(refname:short)' 'refs/heads/20*-joined' | head -1; }
holds() { git -C "$work/origin" log --reverse --format=%s main.."$(joined)" | grep -oE '#[0-9]+' | paste -sd' '; }
marked_joined() { jq -n '{statuses: [{context: "build-and-test", state: "success"}, {context: "tried-on-test", state: "success"}]}' > "$work/answers/status.$(tip "$(joined)").json"; }
workflow() { commit first-branch 1 .github/workflows/a.yml "${1:-one}"; pull 7 first-branch; }

answers; workflow; check "a change to a workflow moves up on its own branch" "#7 first-branch: leveled with main" first-branch
git -C "$work/origin" show "first-branch:$manifest" | grep -q 'Version="1.2026.1224.[0-3]"' && { echo "FAILED: the build was not restamped"; failures=$((failures + 1)); }
[ "$(git -C "$work/origin" show "first-branch:$changelog" | grep -c '^### ')" = 4 ] || { echo "FAILED: a changelog entry was lost"; failures=$((failures + 1)); }
[ "$(grep -o '[a-z-]*.yml/dispatches' "$work/answers/changed" | paste -sd' ')" = "build-and-test.yml/dispatches deploy-eve.yml/dispatches" ] || { echo "FAILED: its build and its try were not both started"; failures=$((failures + 1)); }
rm "$work/answers/changed"; pull 7 first-branch; check "one its worker leveled by hand is tried, since a push starts no try" "already level with main, build and test and test deploy started" ""
echo '{"statuses":[{"context":"build-and-test","state":"pending"}]}' > "$work/answers/status.$(tip first-branch).json"; check "the next waits while one is on its way" "on its way, so the rest wait" ""
failed_check first-branch build-and-test; check "one that failed once leveled steps out and the next moves up" "1 change joined" ""; expect "the next is the one that moved" "$(holds)" "#12"
answers; deploy in_progress "" "$(tip main)"; check "the next is tried while main deploys" "2 changes joined" ""
marked_joined; check "and does not go live until main's deploy has ended" "passed, and waits until main's deploy has ended" ""
deploy completed success "$(tip main)"; check "then it does" "#12: live with" main
answers; workflow; deploy in_progress "" "$(tip main)"; check "a workflow's change, which GitHub merges by itself, waits for main's deploy" "#7 first-branch: waits until main's deploy has ended" ""
answers; deploy completed failure "$(tip main)"; check "nobody moves up after a failed deploy" "ended failure" ""
check "one named by number moves up all the same, to fix main" "#12 second-branch: leveled" second-branch 12

# A merge GitHub started nothing for: main's newest commit is 90 minutes old unless it says otherwise.
started() { grep -oE '(build-and-test|deploy-eve).yml/dispatches -f ref=main' "$work/answers/changed" 2>/dev/null | cut -d/ -f1 | paste -sd' '; }
marked_started() { jq -n --arg at "$(date -u -d "$1 minutes ago" +%FT%TZ)" '{statuses: [{context: "started-by-the-line", state: "success", created_at: $at}]}' > "$work/answers/status.$(tip main).json"; }
answers; deploy completed success "$start"; check "a change on main that nothing deploys is deployed by the line" "so the line started it" ""
expect "its build and its deploy are both started, once" "$(started)" "build-and-test.yml deploy-eve.yml"
expect "its commit is marked as started" "$(grep -c "statuses/$(tip main) .*context=started-by-the-line" "$work/answers/changed")" 1
answers; deploy completed success "$start"; marked_started 2; check "one already started is not started again" "has not started yet" ""; expect "nothing is started twice" "$(started)" ""
answers; deploy completed success "$start"; marked_started 11; check "one started ten minutes ago that never showed fails the run" "is not live" "" "" "" failed
answers; echo '[]' > "$work/answers/pulls.json"; deploy completed success "$start"; check "it is deployed with nobody behind it in the line" "so the line started it" ""
answers; deploy completed failure "$start"; check "a fix that nothing deploys after a failed deploy is deployed too" "so the line started it" ""
answers; commit main 4 main.txt four 1; deploy in_progress "" "$(tip main)"; mv "$work/answers/deploy.json" "$work/answers/deploy.next"; deploy completed success "$start"
check "one just merged is given its three minutes, and GitHub's own run is left to it" "2 changes joined" ""; expect "a run only slow to show is not started twice" "$(started)" ""
answers; live=$(tip main); in_seed checkout --quiet main; echo more > "$work/seed/README.md"; in_seed add -A; in_seed commit --quiet -m notes; in_seed push --quiet origin main
deploy completed success "$live"; check "a merge of notes alone, which deploys nothing, holds nobody" "2 changes joined" ""
answers; rm "$work/answers/deploy.json"; check "a deploy GitHub does not answer about is never read as done" "could not be read" ""
answers; failed_check first-branch deploy-evetest; check "one that failed its try is stepped over" "failed deploy-evetest" ""; expect "and the one behind it moves up" "$(holds)" "#12"
answers; echo '{"statuses":[{"context":"tried-on-test","state":"failure"}]}' > "$work/answers/status.$(tip first-branch).json"; check "one marked failed on the test copy is stepped over" "failed tried-on-test" ""; expect "and the next moves up alone" "$(holds)" "#12"
answers; failed_check first-branch level-branches; check "this workflow's own failure holds no change back" "2 changes joined" ""
answers; commit first-branch 1 main.txt other; pull 7 first-branch; check "one in conflict with main beyond its build number goes back to its worker" "#7: back to its worker, it conflicts in main.txt" ""
expect "it is marked, so it is not tried again until its worker pushes" "$(grep -c "statuses/$(tip first-branch) .*context=back-to-its-worker" "$work/answers/changed")" 1; expect "and the one behind it is tried" "$(holds)" "#12"
answers; workflow; commit first-branch 1 main.txt other; pull 7 first-branch; check "a workflow's change in conflict beyond its build number is left for its run" "conflicts beyond the version" ""
answers; workflow; in_seed checkout --quiet first-branch; in_seed merge --quiet -X ours -m level main > /dev/null 2>&1; GIT_COMMITTER_DATE="$(date -d '50 minutes ago' -R)" in_seed commit --quiet --amend --no-edit; in_seed push --quiet origin first-branch
pull 7 first-branch; echo '{"statuses":[{"context":"build-and-test","state":"pending"}]}' > "$work/answers/status.$(tip first-branch).json"; check "one that never finishes is passed over after 45 minutes" "passed over, not merged after 50 minutes" ""
answers; echo '[]' > "$work/answers/pulls.json"; check "nobody set to merge itself levels nobody" "Nobody is set" ""

# Joining: a joined branch is judged by its own marks.
marked() { jq -n --arg names "${*:2}" '{statuses: ($names | split(" ") | map({context: ., state: "success"}))}' > "$work/answers/status.$1.json"; }
finished() { marked "$(tip "$1")" build-and-test; }
# Two joined branches of one minute share a name, so the one there is set back a minute before the next is made.
set_back() { local name; name=$(joined); git -C "$work/origin" branch -m "$name" "200001010000-$1-joined" 2>/dev/null; }
# The newest that is not one set back.
newest() { git -C "$work/origin" for-each-ref --format='%(refname:short)' 'refs/heads/2026*-joined' 'refs/heads/2027*-joined' | head -1; }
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
expect "the line is looked at again once main's build and deploy have ended" "$(grep -c 'level-branches.yml/dispatches -f ref=main' "$work/answers/changed")" 1
expect "and so is the list of open changes" "$(grep -c 'pull-requests-to-logs.yml/dispatches' "$work/answers/changed")" 1
expect "main's build and deploy are started and each pull request is closed" "$(grep -oE '(build-and-test|deploy-eve).yml/dispatches -f ref=main|pulls/[0-9]+ -f state=closed' "$work/answers/changed" | paste -sd,)" \
  "build-and-test.yml/dispatches -f ref=main,deploy-eve.yml/dispatches -f ref=main,pulls/7 -f state=closed,pulls/12 -f state=closed"

# A try that shared the test copy says so on its commit, and is started again once, whether the change was joined or keeps its own branch.
shared() { jq -n --arg address https://example.com/runs/77 '{statuses: [{context: "build-and-test", state: "pending"}, {context: "tried-on-test", state: "pending", target_url: $address}]}' > "$work/answers/status.$1.json"; }
tries_now() { jq -n --arg sha "$1" --argjson run "$2" '{workflow_runs: [{id: $run, status: "in_progress", head_sha: $sha}]}' > "$work/answers/tries.json"; }
tries_started() { grep -c "deploy-eve.yml/dispatches -f ref=$1" "$work/answers/changed" || true; }
both; check "two are joined, to share the copy" "2 changes joined" ""; name=$(joined); shared "$(tip "$name")"; tries_now "$(tip "$name")" 77
check "a try that shared the copy is started again, though its own run has not ended" "so it is tried again" ""; expect "once more" "$(tries_started "$name")" 2
tries_now "$(tip "$name")" 78; check "one already going again is left to it" "on its way, so the rest wait" ""; expect "and not started a third time" "$(tries_started "$name")" 2
answers; workflow; check "a workflow's change is leveled, to share the copy" "#7 first-branch: leveled" first-branch; pull 7 first-branch; shared "$(tip first-branch)"
check "a workflow's change that shared the copy is tried again too" "so it is tried again" ""; expect "on its own branch" "$(tries_started first-branch)" 2

goes_live() { both; check "two are joined, to go live" "2 changes joined" ""; marked "$(tip "$(joined)")" build-and-test tried-on-test; }
building() { jq -n --arg name "$2" '{check_runs: [{name: $name, status: "in_progress", conclusion: null}]}' > "$work/answers/checks.$(tip "$1").json"; }
third() { commit third-branch 4 third.txt three; pull 13 third-branch; }
goes_live; third; building third-branch built; check "one landing has nobody ready behind it" "#13 third-branch: its build has not finished" main; expect "and main's deploy is still seen through" "$(grep -c 'level-branches.yml/dispatches -f ref=main' "$work/answers/changed")" 1
goes_live; set_back f; tried=$(tip 200001010000-f-joined); third; check "the next is tried while this one goes live" "1 change joined" main
expect "it holds the next alone, on main as it now stands" "$(git -C "$work/origin" log --format=%s "$tried..$(newest)" | grep -oE '#[0-9]+')" "#13"; expect "its parent is what just went live" "$(tip "$(newest)^")" "$tried"
goes_live; third; printf '#!/bin/sh\ncat | grep -q joined && exit 1; exit 0\n' > "$work/origin/hooks/pre-receive"; chmod +x "$work/origin/hooks/pre-receive"
check "a next that cannot be started leaves main watched" "could not be started" main; expect "to its end" "$(grep -c 'level-branches.yml/dispatches -f ref=main' "$work/answers/changed")" 1; expect "and nothing is begun for it" "$(grep -c 'yml/dispatches -f ref=20[0-9]*-joined' "$work/answers/changed")" 2
reruns() { grep -c 'runs/99/rerun-failed-jobs' "$work/answers/changed" || true; }
goes_live; mains deploy-eve in_progress "" 1; mains deploy-eve completed success 1 next; check "main's deploy is watched until it ends" "#12: live with" main; expect "one that passed is not run again" "$(reruns)" 0
goes_live; mains deploy-eve completed failure 1; mains deploy-eve completed success 2 next; check "a deploy of main that fails is run again" "main's deploy-eve failed on its first attempt" main; expect "once" "$(reruns)" 1
goes_live; mains build-and-test completed failure 2; check "one that fails again is left, for the line to stop on" "#12: live with" main; expect "and not run a third time" "$(reruns)" 0
goes_live; mains deploy-eve completed failure 1; mains deploy-eve completed failure 1 next; mains deploy-eve completed success 2 last; check "a list slow to show the second attempt" "#12: live with" main; expect "does not have it asked for twice" "$(reruns)" 1
goes_live; mains deploy-eve completed failure 1; echo rerun-failed-jobs > "$work/answers/refused"; check "a second attempt GitHub refuses is said" "GitHub would not run it again" main; expect "and the line is still looked at again" "$(grep -c 'level-branches.yml/dispatches -f ref=main' "$work/answers/changed")" 1

both; check "two are joined, for main to refuse" "2 changes joined" ""; marked "$(tip "$(joined)")" build-and-test tried-on-test
printf '#!/bin/sh\ncat | grep -q refs/heads/main && exit 1; exit 0\n' > "$work/origin/hooks/pre-receive"; chmod +x "$work/origin/hooks/pre-receive"
# not_seen <times>: main's rule reads the check as pending that many times, then lets the push in.
not_seen() { printf '#!/bin/sh\ncat | grep -q refs/heads/main || exit 0\necho . >> "%s"; [ "$(wc -l < "%s")" -gt %s ] || { echo "- Required status check \\"build-and-test\\" is pending."; exit 1; }\n' "$work/asked" "$work/asked" "$1" > "$work/origin/hooks/pre-receive"; chmod +x "$work/origin/hooks/pre-receive"; rm -f "$work/asked"; }
check "one main refuses says so and fails the run" "main refused it, so changes go one at a time for a day" "" "" "" failed
expect "the refusal is marked on it" "$(grep -c 'context=main-refused' "$work/answers/changed")" 1
echo '{"statuses":[{"context":"main-refused","state":"failure"}]}' > "$work/answers/status.$(tip "$(joined)").json"; check "after a refusal changes go one at a time" "#7 first-branch: leveled" first-branch
goes_live; not_seen 2; check "one main has not yet seen pass is pushed again, and goes live" "#12: live with" main; expect "nothing is marked as refused" "$(grep -c 'context=main-refused' "$work/answers/changed" || true)" 0
goes_live; not_seen 99; check "one main never sees pass is a refusal" "main refused it" "" "" "" failed; expect "after asking six times" "$(wc -l < "$work/asked")" 6

both; commit third-branch 4 third.txt three; commit fourth-branch 5 fourth.txt four; pull 13 third-branch; pull 14 fourth-branch; finished third-branch; finished fourth-branch
check "four are joined" "4 changes joined" ""
failed_check "$(joined)" build-and-test; set_back a
check "a group that failed is split, its first half tried" "so half of them are tried" ""
expect "the first half is the two at the front" "$(git -C "$work/origin" log --format=%s main.."$(newest)" | grep -oE '#[0-9]+' | paste -sd' ')" "#12 #7"
both; check "two are joined, to fail" "2 changes joined" ""; failed_check "$(joined)" deploy-evetest
sleep 1; set_back d; check "a pair that failed is tried one at a time" "1 change joined" ""
failed_check "$(newest)" build-and-test; set_back e; check "the one that fails alone goes back to its worker, and the other is tried" "#7: back to its worker, tried alone on main as it is, failed build-and-test" ""; expect "the other is the one tried" "$(git -C "$work/origin" log --format=%s main.."$(newest)" | grep -oE '#[0-9]+')" "#12"

both; check "two are joined, one of them to change" "2 changes joined" ""; set_back b
commit second-branch 6 second.txt better; pull 12 second-branch; marked "$(tip 200001010000-b-joined)" build-and-test tried-on-test
check "a group is let go when a change in it was pushed to again" "#12 has changed since it was joined" ""
both; check "two are joined, main to move" "2 changes joined" ""; marked "$(tip "$(joined)")" build-and-test tried-on-test; set_back c
commit main 7 more.txt more; deploy completed success "$(tip main)"; check "one tried on a main that has moved is not moved to it, but joined again" "2 changes joined" ""

answers; building second-branch built; check "one still building is not joined" "#12 second-branch: not joined, its build has not finished" ""; expect "and holds nobody" "$(holds)" "#7"
answers; building first-branch built; check "one still building at the front lets the next move up" "#7 first-branch: its build has not finished, so the next moves up" ""; expect "the next is tried" "$(holds)" "#12"
answers; echo '[]' > "$work/answers/pulls.json"; rm "$work/answers/pull.12.json"; pull 7 first-branch; check "one with nobody to join is tried as a joined branch of one" "1 change joined" ""
marked "$(tip "$(joined)")" build-and-test tried-on-test; tried=$(tip "$(joined)"); check "and goes live as it was tried" "#7: live with" main; expect "main is that commit" "$(tip main)" "$tried"
answers; workflow; check "a workflow's change behind the front is not joined" "#7 first-branch: leveled" first-branch
answers; commit second-branch 2 .github/workflows/a.yml two; pull 12 second-branch; check "one behind another that changes a workflow waits for its own turn" "#12 second-branch: not joined, it changes a workflow" ""
both; commit second-branch 2 first.txt two; pull 12 second-branch; finished second-branch; check "two that change one file in ways that cannot meet are not joined" "#12 second-branch: not joined, it conflicts in first.txt" ""; expect "and the second is not sent back for it" "$(grep -c back-to-its-worker "$work/answers/changed")" 0
both; commit first-branch 1 eve-functions/README.md one; pull 7 first-branch; commit second-branch 2 eve-documentation/a.drawio two; pull 12 second-branch; check "notes and the diagram keep nobody apart" "2 changes joined" ""
both; commit second-branch 2 eve-interface/Deploy/EveOAuth.cs two; pull 12 second-branch; finished second-branch; check "sign-in goes alone" "#12 second-branch: not joined, sign-in" ""
both; commit second-branch 2 eve-interface/Deploy/eve-graph-schema.kql ".create-merge table Turns (Person: string)"; pull 12 second-branch; finished second-branch; check "a table's columns go alone" "not joined, a table's columns" ""
both; commit first-branch 1 tools/hearth/setup.ps1 one; pull 7 first-branch; finished first-branch; check "Hearth at the front goes alone" "#7 first-branch: goes alone, Hearth" ""; expect "it is tried by itself" "$(holds)" "#7"
both; jq '.body = "What it does.\nTry alone: it changes how a try is counted."' "$work/answers/pull.7.json" > "$work/entry"; cp "$work/entry" "$work/answers/pull.7.json"; check "one whose worker asks is tried alone" "goes alone, its worker asked" ""
both; commit first-branch 1 eve-service/Tray.cs one; pull 7 first-branch; commit second-branch 2 eve-service/Tray.cs two; pull 12 second-branch; in_seed checkout --quiet first-branch; in_seed rm --quiet first.txt; GIT_COMMITTER_DATE="$(date -d '90 minutes ago' -R)" in_seed commit --quiet --amend -m service; in_seed push --quiet --force origin first-branch; pull 7 first-branch
check "the program on the owner's machines alone goes alone" "#7 first-branch: goes alone, only the program on the owner's machines" ""
both; commit first-branch 1 eve-service/Tray.cs one; pull 7 first-branch; check "with other files it is joined" "2 changes joined" ""
both; jq '.body = "⚠️ Big change. It could break."' "$work/answers/pull.12.json" > "$work/entry"; cp "$work/entry" "$work/answers/pull.12.json"; check "a big change goes alone" "not joined, a big change" ""
# Two that change one file and still merge go together, since what is tried is the two of them joined.
both; for branch in first-branch second-branch; do commit $branch 1 $branch.txt x; done
in_seed checkout --quiet main; seq 1 20 > "$work/seed/shared.txt"; in_seed add -A; in_seed commit --quiet -m shared; in_seed push --quiet origin main; start=$(in_seed rev-parse HEAD); deploy completed success "$(tip main)"
for change in "21 top 1" "22 end 20"; do
  read -r number branch line <<< "$change"; in_seed checkout --quiet -B "$branch" "$start"; sed -i "${line}s/.*/$branch/" "$work/seed/shared.txt"; in_seed commit --quiet -am "$branch"; in_seed push --quiet origin "$branch"
  rm -f "$work/answers/pull.7.json" "$work/answers/pull.12.json"; commit main 8 main.txt "$branch"; pull "$number" "$branch"; finished "$branch"
done; deploy completed success "$(tip main)"
check "two that meet in a file and merge are joined" "2 changes joined" ""
expect "both are in the file that was tried" "$(git -C "$work/origin" show "$(joined):shared.txt" | grep -cxE 'top|end')" 2

# One cut from another that has gone live since is read by what it adds to main now, not by what the other changed.
answers; commit first-branch 1 tools/hearth/setup.ps1 one; commit second-branch 2 second.txt two; in_seed checkout --quiet second-branch; in_seed merge --quiet -X ours -m "built on the first" first-branch > /dev/null 2>&1; in_seed push --quiet origin second-branch
in_seed checkout --quiet main; in_seed checkout --quiet first-branch -- tools/hearth first.txt; in_seed commit --quiet -m "the first, live"; in_seed push --quiet origin main; deploy completed success "$(tip main)"
rm "$work/answers/pull.7.json"; pull 12 second-branch; third; check "one built on a change that is live is not kept alone for it" "2 changes joined" ""

# Its place in the line.
go_first() { jq '.body = "What it does.\nGo first: it stops a loss."' "$work/answers/pull.$1.json" > "$work/entry"; cp "$work/entry" "$work/answers/pull.$1.json"; jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"; }
both; go_first 12; check "one whose worker says so goes first" "2 changes joined" ""; expect "ahead of a lower number, which still goes with it" "$(git -C "$work/origin" log --format=%s main.."$(joined)" | grep -oE '#[0-9]+' | paste -sd' ')" "#7 #12"
answers; in_seed checkout --quiet second-branch; in_seed merge --quiet -X ours -m level main > /dev/null 2>&1; in_seed push --quiet origin second-branch; pull 12 second-branch; marked "$(tip second-branch)" tried-on-test
check "one ahead of a change GitHub is about to merge waits for it" "#12 second-branch: on its way, so the rest wait" ""

# With a second copy of eve the next is joined on top of the one on its way and tried beside it, so it is still what was tried once that one is live.
two_copies() { in_seed checkout --quiet main; echo '{"testCopies":["test02"]}' > "$work/seed/appsettings.json"; in_seed add -A; in_seed commit --quiet -m copies; in_seed push --quiet origin main; deploy completed success "$(tip main)"; }
try_alone() { jq '.body = "Try alone: it is told apart."' "$work/answers/pull.$1.json" > "$work/entry"; cp "$work/entry" "$work/answers/pull.$1.json"; jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"; }
names() { git -C "$work/origin" for-each-ref --format='%(refname:short)' 'refs/heads/20*-joined'; }
own() { git -C "$work/origin" log --reverse --format=%s "$1..$2" | grep -oE '#[0-9]+' | paste -sd' '; }
beside() { both; two_copies; try_alone 7; check "one that goes alone and the next are started in one look" "on its way, so the rest wait" ""; first=$(names | sed -n 1p); second=$(names | sed -n 2p); }
beside; expect "each on a joined branch of its own" "$(own main "$first") $(own "$first" "$second")" "#7 #12"; expect "the second made on the first" "$(tip "$second^")" "$(tip "$first")"
expect "and each a build of its own" "$(git -C "$work/origin" show "$first:$manifest" "$second:$manifest" | sort -u | wc -l)" 2
third; check "with both copies taken the rest wait" "$first, $second: on its way, so the rest wait" ""
passed="$(tip "$second")"; marked "$passed" build-and-test tried-on-test; check "the second waits for the first though it passed sooner, and its copy takes the next" "1 change joined" ""
expect "on top of both" "$(own "$second" "$(names | sed -n 3p)")" "#13"
marked "$(tip "$first")" build-and-test tried-on-test; check "the first goes live alone" "#7: live with $first" main; expect "main is what was tried" "$(tip main)" "$(tip "$first")"
expect "the pull request of the one still in line stays open" "$(grep -c 'pulls/12 -f state=closed' "$work/answers/changed" || true)" 0
rm "$work/answers/pull.7.json"; jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"; deploy completed success "$(tip main)"; check "the second follows as it was tried" "#12: live with $second" main; expect "main is that very commit" "$(tip main)" "$passed"
beside; failed_check "$first" deploy-evetest; check "one that fails goes back alone, and the one tried on top of it is joined again" "#7: back to its worker" ""; expect "on main as it is" "$(own main "$(names | tail -1)")" "#12"
beside; failed_check "$second" build-and-test; third; check "one that fails on top of another is not judged yet" "is judged once what is beneath it is live" ""; expect "nor sent back" "$(grep -c back-to-its-worker "$work/answers/changed" || true)" 0
marked "$(tip "$first")" build-and-test tried-on-test; check "once that one is live it is" "#12: back to its worker" main; expect "and the next is tried in its place" "$(own main "$(names | tail -1)")" "#13"
beside; commit second-branch 6 second.txt better; pull 12 second-branch; try_alone 7; check "one on top that was pushed to again is joined afresh" "#12 has changed since it was joined" ""; expect "still on the first" "$(own "$first" "$(names | tail -1)")" "#12"
both; two_copies; try_alone 7; commit second-branch 2 first.txt two; pull 12 second-branch; check "one that meets another on its way waits for it" "#12 second-branch: not joined, it conflicts in first.txt" ""; expect "and is not sent back" "$(grep -c back-to-its-worker "$work/answers/changed" || true)" 0
both; two_copies; try_alone 7; commit second-branch 2 .github/workflows/a.yml two; pull 12 second-branch; third; check "a workflow's change waits until nothing is on its way" "#12 second-branch: waits until what is on its way is live, and the rest behind it" ""
big() { jq '.body = "⚠️ Big change. It could break."' "$work/answers/pull.$1.json" > "$work/entry"; cp "$work/entry" "$work/answers/pull.$1.json"; jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"; }
both; two_copies; try_alone 7; big 12; check "so does a big one, which may change what the copies share" "#12 second-branch: waits until what is on its way is live" ""
both; two_copies; big 7; check "and nothing is tried beside a big one" "is tried with nothing beside it" ""; expect "it is on its way by itself" "$(names | wc -l) $(holds)" "1 #7"
sign_in() { commit "$2" 1 eve-interface/Deploy/EveOAuth.cs one; pull "$1" "$2"; finished "$2"; try_alone "$1"; }
both; two_copies; sign_in 7 first-branch; check "nor beside a sign-in change, whose gateway every copy shares, even one whose worker asks" "is tried with nothing beside it" ""; expect "it too is by itself" "$(names | wc -l) $(holds)" "1 #7"
both; two_copies; try_alone 7; sign_in 12 second-branch; check "and it waits until nothing is on its way" "#12 second-branch: waits until what is on its way is live" ""

# Only what eve approved stands in the line. Her words name the commit she read, and hold while nothing but main and the build number has come in since.
unsaid() { rm "$work/answers/comments.$1.json"; }
answers; unsaid 7; check "one eve has not approved is named" "#7 first-branch: finished, and waits for eve's approval" ""; expect "and the next moves up without it" "$(holds)" "#12"
answers; unsaid 7; unsaid 12; check "with nobody approved nothing is joined" "Nobody in the line is approved" ""
answers; unsaid 7; check "one named by number moves up without her, to fix main" "#7 first-branch: leveled" first-branch 7
answers; unsaid 7; said 7 "Approved by eve: $(tip first-branch)" NONE; check "a stranger's comment approves nothing" "#7 first-branch: finished, and waits for eve's approval" ""
answers; unsaid 7; said 7 "Approved by eve: read whole, no commit named"; check "nor do her words without the commit she read" "#7 first-branch: finished, and waits for eve's approval" ""
answers; unsaid 7; approved=$(tip first-branch); said 7 "Approved by eve: ${approved:0:8}."; check "its first eight letters are enough" "2 changes joined" ""
answers; in_seed checkout --quiet first-branch; in_seed merge --quiet -X ours -m level main > /dev/null 2>&1; commit first-branch 9 first.txt one; pushed 7 first-branch
check "her approval holds when main and a build number come in" "2 changes joined" ""
answers; commit first-branch 1 first.txt "one more"; pushed 7 first-branch; check "a line written after it takes it off" "#7 first-branch: changed since eve approved" ""
answers; commit first-branch 1 first.txt "one more"; pull 7 first-branch; check "until she approves that too" "2 changes joined" ""
answers; in_seed checkout --quiet first-branch; printf 'check\nact\n' > "$work/seed/first.txt"; in_seed commit --quiet -am ordered; in_seed push --quiet origin first-branch; pull 7 first-branch
printf 'act\ncheck\n' > "$work/seed/first.txt"; in_seed commit --quiet -am swapped; in_seed push --quiet origin first-branch; pushed 7 first-branch; check "two of her lines in the other order do too" "#7 first-branch: changed since eve approved" ""
answers; commit first-branch 1 other.txt one; pushed 7 first-branch; check "a file added after it does as well" "changed since eve approved" ""
answers; in_seed checkout --quiet first-branch; sed -i 's/ \/>/ Name="other" \/>/' "$work/seed/$manifest"; in_seed commit --quiet -am manifest; in_seed push --quiet origin first-branch; pushed 7 first-branch; check "and a change to the manifest beyond its build number" "changed since eve approved" ""
answers; said 7 "Not approved by eve: one thing is missing"; check "one she took back waits" "#7 first-branch: finished, and waits for eve's approval" ""
answers; said 7 "Approved by eve: 0123456789abcdef0123456789abcdef01234567"; check "a commit that is not the branch's own approves nothing" "changed since eve approved 01234567" ""
answers; check "every approval is read at once" "2 changes joined" ""; expect "in one request, from when the oldest of them was opened" "$(wc -l < "$work/answers/comments.asked") $(grep -o 'since=[^&]*' "$work/answers/comments.asked")" "1 since=2026-12-24T02:00:00Z"
answers; touch "$work/answers/comments.refused"; check "when GitHub won't say, nobody moves up, and why is said" "Nobody moves up: what eve approved could not be read from GitHub" ""

# The changelog is joined by whole entries: the very shapes git's union broke on December 24, a branch that holds entries main has, and one main lost.
entry() { printf '### %s\n\n%s\nSubstrate: unchanged.\n\n' "$1" "$2"; }
write_changelog() { in_seed checkout --quiet "$1" 2>/dev/null || in_seed checkout --quiet -b "$1" "${3:-$start}"; { printf '# Changelog\n\n'; cat; } > "$work/seed/$changelog"; in_seed add -A; in_seed commit --quiet -m "$2"; }
headings() { grep '^### ' "$work/seed/$changelog" | cut -c5- | paste -sd' '; }
words_of() { awk -v heading="### $1" '$0 == heading { found = 1; next } /^### / { found = 0 } found && NF' "$work/seed/$changelog" | head -1; }
join_entries() { (cd "$work/seed" && git checkout --quiet main && python3 tools/join-changelog.py main "$1"); }
check_entries() { (cd "$work/seed" && python3 tools/join-changelog.py --check main > "$work/entry") && echo whole || tail -n +2 "$work/entry" | cut -c5- | paste -sd' '; }
answers; { entry shared "Shared words."; entry older "Older words."; } | write_changelog main two; shared=$(in_seed rev-parse HEAD)
{ entry live "Live words."; entry shared "Shared words."; entry older "Older words."; } | write_changelog main three
{ entry mine "My words."; entry second "Second words."; entry shared "Shared words."; entry older "Older words."; } | write_changelog mine four "$shared"
join_entries mine; expect "a change's entries go on top of main's" "$(headings)" "mine second live shared older"
expect "each keeps its own words" "$(words_of mine)|$(words_of second)|$(words_of live)" "My words.|Second words.|Live words."
join_entries main; expect "a change that adds none leaves it as it is" "$(in_seed status --porcelain)" ""
{ entry mine "My words."; entry shared "Other words."; } | write_changelog altered five "$shared"
join_entries altered; expect "main's words stand, altered or left out by a change" "$(headings) $(words_of shared)" "mine live shared older Shared words."
in_seed checkout --quiet --force altered; expect "and the check names both before the push" "$(check_entries)" "shared older"
{ entry shared "Whole words."; entry older "Older words."; } | write_changelog mended $'six\n\nChangelog: mends an entry' "$shared"
expect "a change that says it mends an entry passes the check" "$(check_entries)" whole
join_entries mended; expect "and its mend goes live" "$(headings) $(words_of shared)" "live shared older Whole words."
in_seed checkout --quiet --force main; { entry live "Live words."; entry shared "Later words."; entry older "Older words."; } | write_changelog main seven
join_entries mended; expect "but never over a later one" "$(words_of shared)" "Later words."
in_seed checkout --quiet --force mine; expect "a branch behind main is not asked for what it has not seen" "$(check_entries)" whole

# The words that make GitHub start nothing are caught on the branch, before they are main's.
words() { in_seed checkout --quiet -B words "$start"; for said in "$@"; do in_seed commit --quiet --allow-empty -m "$said"; done; (cd "$work/seed" && bash "$tools/check-skip-marks.sh" "$start" > "$work/entry" 2>&1) && echo clean || grep -c '^[0-9a-f]\{7,\} ' "$work/entry"; }
expect "clean words pass" "$(words "one" "skip the CI talk")" clean
expect "a mark in a title or beneath it is found" "$(words "one [skip ci]" "two" $'three\n\nskip-checks: true' "four [Actions Skip]")" 3

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
