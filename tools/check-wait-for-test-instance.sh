#!/usr/bin/env bash
# Plays wait-for-test-instance.sh against a stand-in for GitHub's answers, so each rule of the line for the test copy is tried before a push
# rather than on the test copy itself. Usage: check-wait-for-test-instance.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"

# The stand-in gh answers from one file a question, run through the caller's own --jq; a file numbered .1 answers the first look only, one named for
# a run or a commit answers about that one alone, and a file that is not there is a question GitHub refused.
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
case "$2" in
  */jobs) answer=jobs.$(basename "$(dirname "$2")") ;;
  */actions/runs/*) answer=own ;;
  */build-and-test.yml/*) answer=build; about=${2#*head_sha=}; about=${about%%&*}; [ -e "$ANSWERS/build.$about.json" ] && answer=build.$about ;;
  */deploy-eve.yml/*) answer=runs ;;
  */pulls*) answer=pulls ;;
  */compare/*) answer=files ;;
esac
looks=$(( $(cat "$ANSWERS/$answer.looks" 2>/dev/null || echo 0) + 1 ))
echo "$looks" > "$ANSWERS/$answer.looks"
file="$ANSWERS/$answer.json"
[ -e "$ANSWERS/$answer.$looks.json" ] && file="$ANSWERS/$answer.$looks.json"
[ -s "$file" ] || exit 1
jq -r "$4" "$file"
GH
chmod +x "$work/bin/gh"

run() { printf '{"id":%s,"created_at":"2026-12-23T%sZ","status":"%s","conclusion":%s,"event":"workflow_dispatch","actor":{"login":"%s"},"head_branch":"%s","head_sha":"c%s"}' "$1" "$2" "$3" "$4" "${6:-somebody}" "$5" "$1"; }
own=$(run 20 20:00:00 in_progress null mine)
ahead=$(run 10 19:50:00 in_progress null theirs)
behind=$(run 30 20:10:00 in_progress null later)
files() { printf '%s\n' "$@" | jq -R 'split(" ") | {filename: .[0], changes: (.[1] // "2" | tonumber)}' | jq -s '{files: .}'; }
runs() { local IFS=,; echo "{\"workflow_runs\":[$*]}"; }

failures=0
# check <what it covers> <words the last line must hold> <given up: yes or no>, on the answers already written.
check() {
  : > "$work/output"
  local said given=no
  said=$(ANSWERS="$work/answers" PATH="$work/bin:$PATH" GITHUB_OUTPUT="$work/output" LOOK_AT_TEST_INSTANCE_SECONDS=1 WAIT_FOR_TEST_INSTANCE_SECONDS=3 \
    bash "$tools/wait-for-test-instance.sh" owner/repository 20 ${copies:+"$copies"} 2>/dev/null | tail -1) || true
  grep -q '^given-up=true$' "$work/output" && given=yes
  if [[ "$said" == *"$2"* && "$given" == "$3" ]]; then echo "passed: $1"; else echo "FAILED: $1: said \"$said\", gave up $given"; failures=$((failures + 1)); fi
}
# at <run> <a job's name> <its status> [the wait's own status, for a run cut before there were more copies]: where another run says it is.
at() { jq -n --arg name "$2" --arg status "$3" --arg waited "${4:-completed}" '{jobs: [{name: $name, status: $status, steps: [{name: "wait for the test instance", status: $waited}]}]}' > "$work/answers/jobs.$1.json"; }
waits() { at "$1" take-a-copy in_progress in_progress; }
tries() { at "$1" "try on $2" "${3:-in_progress}"; }
copies=""
# A free line, a passed build and an open pull request; each case then changes one answer.
answers() {
  rm -rf "$work/answers"; mkdir "$work/answers"
  echo "$own" > "$work/answers/own.json"
  runs "$own" "$behind" > "$work/answers/runs.json"
  runs "$(run 21 20:00:00 completed '"success"' mine)" > "$work/answers/build.json"
  echo '[]' > "$work/answers/pulls.json"
  files eve-interface/StorageLayout.cs eve-tests/GraphSchemaTests.cs eve-interface/Package.appxmanifest > "$work/answers/files.json"
  waits 10; waits 30; waits 40
}

answers; check "nobody ahead and the build passed takes the turn" "free" no
answers; runs "$own" > "$work/answers/runs.json"; check "with no other run at all the turn is taken" "test is free" no
answers; runs "$own" "$ahead" > "$work/answers/runs.1.json"; check "a run ahead is waited for, then the turn is taken" "free" no
answers; runs "$own" "$ahead" > "$work/answers/runs.json"; check "a run ahead that never ends fails the step, named" "still behind theirs" no
answers; rm "$work/answers/runs.json"; check "a line GitHub does not answer is never read as free" "still behind unread" no
answers; runs "$own" "$(run 25 20:05:00 queued null mine)" > "$work/answers/runs.json"; check "a newer run on the branch replaces this one" "replaced by run 25" yes
answers; runs "$own" "$(run 25 20:05:00 queued null mine 'github-actions[bot]')" > "$work/answers/runs.json"; check "a run level branches started replaces this one" "replaced by run 25" yes
answers; echo '[{"number":7,"closed_at":"2026-12-23T20:05:00Z","merged_at":"2026-12-23T20:05:00Z"}]' > "$work/answers/pulls.json"; check "a merged pull request gives up the turn" "#7 merged" yes
answers; runs "$(run 21 20:00:00 completed '"failure"' mine)" > "$work/answers/build.json"; check "a failed build gives up the turn" "its build and test failed" yes
answers; runs "$(run 21 20:00:00 completed '"failure"' mine)" > "$work/answers/build.json"; runs "$own" "$ahead" > "$work/answers/runs.json"; check "a failed build gives up while still in line" "its build and test failed" yes
answers; runs "$(run 21 20:00:00 completed '"failure"' mine 'github-actions[bot]')" > "$work/answers/build.json"; check "a failed build level branches started gives up the turn" "its build and test failed" yes
answers; runs "$(run 21 20:00:00 in_progress null mine)" > "$work/answers/build.1.json"; check "a build still running at the front is waited for" "free" no
answers; runs "$(run 21 20:00:00 in_progress null mine)" > "$work/answers/build.json"; check "a build that never ends is named, not deployed over" "still behind its own build and test" no
answers; rm "$work/answers/build.json"; check "a build GitHub does not answer about is never read as passed" "still behind its own build and test" no
answers; runs "$(run 21 20:00:00 completed '"cancelled"' mine)" > "$work/answers/build.json"; check "a cancelled build is no verdict and the turn is taken" "free" no
answers; echo '{"workflow_runs":[]}' > "$work/answers/build.json"; check "a commit with no build of its own takes the turn" "free" no

# A branch about to go live, started by level branches, goes ahead of runs started by hand and still waiting, never of a deploy already started.
leveled=$(run 40 20:20:00 in_progress null leveled 'github-actions[bot]')
building() { runs "$(run 21 20:00:00 in_progress null any)"; }
building() { runs "$(run 21 20:00:00 in_progress null any)"; }
from_the_line() { run 20 20:00:00 in_progress null mine 'github-actions[bot]' > "$work/answers/own.json"; }
answers; runs "$own" "$leveled" > "$work/answers/runs.json"; check "a run started by hand lets one about to go live past, though it came later" "still behind leveled" no
answers; from_the_line; runs "$ahead" "$behind" > "$work/answers/runs.json"; check "one about to go live goes ahead of runs started by hand and still waiting" "test is free" no
rm "$work/answers/"*.looks; building > "$work/answers/build.json"; check "it is tried while its own build runs, since main takes only a commit that passed both" "test is free" no
runs "$(run 21 20:00:00 completed '"failure"' mine)" > "$work/answers/build.json"; check "one whose build has already failed gives up the turn all the same" "its build and test failed" yes
answers; from_the_line; runs "$ahead" "$behind" > "$work/answers/runs.json"; at 30 deploy-evetest in_progress; check "one about to go live waits for a deploy already started, though it was started later" "still behind later" no
rm "$work/answers/jobs.30.json"; check "a run GitHub does not answer about is read as deploying" "still behind later" no
waits 30; mv "$work/answers/jobs.30.json" "$work/answers/jobs.30.1.json"; tries 30 test; rm "$work/answers/"*.looks; check "a run that had just taken its turn is caught by the second look" "still behind later" no
answers; from_the_line; runs "$(run 10 19:50:00 in_progress null theirs 'github-actions[bot]')" > "$work/answers/runs.json"
check "two about to go live go in the order they came" "still behind theirs" no

# With more than one copy of eve, each takes one nobody is on, and the lock in deploy-eve.yml keeps apart two that choose the same one at once.
copies="test test02"
answers; runs "$own" > "$work/answers/runs.json"; check "with two copies and no other run at all the first is taken" "test is free" no
answers; check "with both copies free the first is taken" "test is free" no
expect_copy() { local said; said=$(sed -n 's/^copy=//p' "$work/output"); if [ "$said" = "$2" ]; then echo "passed: $1"; else echo "FAILED: $1: \"$said\", not \"$2\""; failures=$((failures + 1)); fi; }
expect_copy "and named for the try to use" test
answers; runs "$own" "$ahead" > "$work/answers/runs.json"; tries 10 test; check "a run on the first copy leaves the second" "test02 is free" no; expect_copy "which is the one named" test02
tries 10 test02; check "one on the second leaves the first" "test is free" no
waits 10; check "one ahead and still waiting is left the first free copy" "test02 is free" no
tries 10 test completed; check "one whose try has ended holds no copy" "test is free" no
at 10 "try on" completed; check "one that gave up its turn holds none" "test is free" no
at 10 deploy-evetest in_progress; check "a branch cut before there were more copies is on the first" "test02 is free" no
answers; runs "$own" "$ahead" "$(run 11 19:51:00 in_progress null another)" > "$work/answers/runs.json"; check "as many ahead as there are copies are waited for" "still behind theirs, another" no
answers; runs "$own" "$behind" "$ahead" > "$work/answers/runs.json"; tries 10 test; tries 30 test02; check "a later one already on a copy keeps it" "still behind later, theirs" no
answers; runs "$own" "$ahead" > "$work/answers/runs.json"; rm "$work/answers/jobs.10.json"; check "one GitHub does not answer about may be on any copy" "still behind theirs" no
answers; rm "$work/answers/runs.json"; check "a line GitHub does not answer is not read as free with more copies either" "still behind unread" no
answers; run 20 20:00:00 in_progress null mine 'github-actions[bot]' > "$work/answers/own.json"; runs "$ahead" "$(run 40 19:55:00 in_progress null leveled 'github-actions[bot]')" > "$work/answers/runs.json"; tries 40 test; tries 10 test02
check "one about to go live waits while both are taken, one of them by hand" "still behind theirs, leveled" no
copies=""

answers; runs "$own" > "$work/answers/runs.json"; run 20 20:00:00 in_progress null 202612232000-joined 'github-actions[bot]' > "$work/answers/own.json"; check "a joined branch made from main as it is takes the turn" "free" no
echo '{"behind_by": 1, "files": [{"filename": "eve-interface/StorageLayout.cs", "changes": 2}]}' > "$work/answers/files.json"; check "one main has moved past, which can no longer go live, gives it up" "main has moved past it" yes
answers; echo '{"behind_by": 1, "files": [{"filename": "eve-interface/StorageLayout.cs", "changes": 2}]}' > "$work/answers/files.json"; check "a worker's own branch behind main is tried all the same" "free" no

manifest=eve-interface/Package.appxmanifest
answers; files eve-tests/A.cs README.md .claude/skills/a/SKILL.md tools/check-before-push.sh tools/level-branches.sh tools/mark-tried-on-test.sh .github/workflows/level-branches.yml tools/hearth/deploy-hearth.ps1 "$manifest" > "$work/answers/files.json"; check "tests, notes, checks and Hearth's rebuild alone give up the turn" "changes nothing Deploy All publishes" yes
answers; files eve-service/TrayPanel.cs eve-tests/ServiceTests.cs "$manifest" > "$work/answers/files.json"; check "the program on the owner's machines alone gives up the turn" "changes nothing Deploy All publishes" yes
answers; files eve-service/TrayPanel.cs eve-interface/Data/HearthWork.cs "$manifest" > "$work/answers/files.json"; check "with a file it shares with the rest it is tried" "free" no
answers; files eve-service/TrayPanel.cs eve-deploy/GetApprovals.cs "$manifest" > "$work/answers/files.json"; check "with eve-deploy it is tried" "free" no
answers; files README.md .github/workflows/deploy-eve.yml > "$work/answers/files.json"; check "a change to the deploy workflow is tried" "free" no
answers; files README.md tools/publish-package.ps1 > "$work/answers/files.json"; check "a script Deploy All runs is tried" "free" no
answers; files README.md "$manifest 6" > "$work/answers/files.json"; check "a manifest changed beyond its build number is tried" "free" no
answers; rm "$work/answers/files.json"; check "files GitHub does not answer about are tried" "free" no

# mark <what it covers> <what is posted: "state|words", or nothing> <job's status> <given up> <nothing to publish> <what the deploy said> [its copy]
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
if [ "$2" != -X ]; then
  case "$2" in */jobs) file=jobs.$(basename "$(dirname "$2")") ;; *) file=runs ;; esac
  [ -e "$ANSWERS/$file.json" ] || exit 1
  jq -r "$4" "$ANSWERS/$file.json"; exit
fi
for word in "$@"; do case "$word" in state=*) state=${word#state=} ;; description=*) words=${word#description=} ;; esac; done
echo "$state|$words" > "$POSTED"
GH
mark() {
  local posted
  rm -f "$work/posted"; printf '%b' "$6" > "$work/said"
  POSTED="$work/posted" ANSWERS="$work/answers" LOOK_AT_RUNS_SECONDS=0 PATH="$work/bin:$PATH" bash "$tools/mark-tried-on-test.sh" owner/repository c20 "$3" "$4" "$5" "$work/said" https://example.com/runs/20 ${7:+"$7"} > /dev/null
  posted=$(cat "$work/posted" 2>/dev/null) || posted=""
  if [ "$posted" = "$2" ]; then echo "passed: $1"; else echo "FAILED: $1: posted \"$posted\""; failures=$((failures + 1)); fi
}
rows='Deploy of evetest: 103 of 103 rows done, 0 not\n'
answered='Use: test answered 3 of 3, elapsed 2s\n'
# deployed <run> <when its deploy began, or nothing> [when it ended] [its job, which names its copy]: a run's own steps. Run 20, the one marked, began at 20:24:55.
deployed() { jq -n --arg job "${4:-deploy-evetest}" --arg began "$2" --arg ended "${3:-}" '{jobs: [{name: $job, steps: [{name: "Run ./.github/actions/deploy-instance", conclusion: null, started_at: (if $began == "" then null else $began end), completed_at: (if $ended == "" then null else $ended end)}]}]}' > "$work/answers/jobs.$1.json"; }
others() { jq -n '{workflow_runs: ([{id: 20, head_branch: "mine", updated_at: "2026-12-24T20:29:00Z"}, {id: 5, head_branch: "main", updated_at: "2026-12-24T20:29:00Z"}] + $ARGS.positional | map(if type == "string" then {id: 30, head_branch: ., updated_at: "2026-12-24T20:29:00Z"} else . end))}' --args "$@" > "$work/answers/runs.json"; }
rm -rf "$work/answers"; mkdir "$work/answers"; deployed 20 2026-12-24T20:24:56Z; others
mark "a commit that was tried is marked with what was tried" "success|103 of 103 rows, answered 3 of 3" success "" "" "$rows$answered"
mark "one whose tools its copy lacks says so" "success|103 of 103 rows, answered 3 of 3, front door not tried" success "" "" "Skipped: API Management MCP Server: evetest-mcp is left as main last wrote it; main's deploy writes it; probe Differs: evetest-mcp has no get_questions_asked tool\n$rows$answered"
mark "one whose tools its copy has says nothing of them" "success|103 of 103 rows, answered 3 of 3" success "" "" "Skipped: API Management MCP Server: evetest-mcp is left as main last wrote it; main's deploy writes it; probe Exists: https://example.com/evetest-mcp/mcp\n$rows$answered"
mark "a commit with nothing to publish is marked so" "success|nothing to publish" success true true ""
mark "a turn given up is not marked" "" success true "" ""
mark "a try that failed is marked failed" "failure|failed on the test copy, 101 of 103 rows, answered 3 of 3" failure "" "" "Deploy of evetest: 101 of 103 rows done, 2 not\n$answered"
mark "a wait that ran out is not marked, since nothing was tried" "" failure "" "" ""
mark "a deploy that tried nothing is not marked" "" success "" "" "no test copy yet\n"
# Two branches cut under different rules once took the copy five seconds apart, and one of them was about to go live.
shared="pending|to be tried again, the copy was shared with theirs"
others theirs; deployed 30 2026-12-24T20:25:01Z; mark "a try that shared the copy with another branch's deploy proves nothing" "$shared" success "" "" "$rows$answered"
mark "one that failed while sharing it proves nothing either" "$shared" failure "" "" "$rows"
deployed 30 2026-12-24T20:20:00Z 2026-12-24T20:25:30Z; mark "one whose deploy ended after this one began shared it too" "$shared" success "" "" "$rows$answered"
deployed 30 2026-12-24T20:20:00Z 2026-12-24T20:24:50Z; mark "one that was done before this one began did not" "success|103 of 103 rows, answered 3 of 3" success "" "" "$rows$answered"
deployed 30 ""; mark "one still waiting its turn did not" "success|103 of 103 rows, answered 3 of 3" success "" "" "$rows$answered"
deployed 20 2026-12-24T20:24:56Z "" "try on test02"; deployed 30 2026-12-24T20:25:01Z; mark "one on another copy in the same minutes shares nothing" "success|103 of 103 rows, answered 3 of 3" success "" "" "$rows$answered" test02
deployed 30 2026-12-24T20:25:01Z "" "try on test02"; mark "one on the same further copy does" "$shared" success "" "" "$rows$answered" test02
rm "$work/answers/runs.json"; mark "runs GitHub does not answer about are never read as nobody" "pending|to be tried again, the copy was shared with somebody GitHub does not name" success "" "" "$rows$answered"

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
