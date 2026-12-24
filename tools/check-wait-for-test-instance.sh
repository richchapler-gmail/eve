#!/usr/bin/env bash
# Plays wait-for-test-instance.sh against a stand-in for GitHub's answers, so each rule of the line for the test copy is tried before a push
# rather than on the test copy itself. Usage: check-wait-for-test-instance.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"

# The stand-in gh answers from one file a question, run through the caller's own --jq; a file numbered .1 answers the first look only,
# and a file that is not there is a question GitHub refused.
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
case "$2" in
  */actions/runs/*) answer=own ;;
  */build-and-test.yml/*) answer=build ;;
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

run() { printf '{"id":%s,"created_at":"2026-12-23T%sZ","status":"%s","conclusion":%s,"event":"%s","head_branch":"%s","head_sha":"c%s"}' "$1" "$2" "$3" "$4" "${6:-push}" "$5" "$1"; }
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
    bash "$tools/wait-for-test-instance.sh" owner/repository 20 2>/dev/null | tail -1) || true
  grep -q '^given-up=true$' "$work/output" && given=yes
  if [[ "$said" == *"$2"* && "$given" == "$3" ]]; then echo "passed: $1"; else echo "FAILED: $1: said \"$said\", gave up $given"; failures=$((failures + 1)); fi
}
# A free line, a passed build and an open pull request; each case then changes one answer.
answers() {
  rm -rf "$work/answers"; mkdir "$work/answers"
  echo "$own" > "$work/answers/own.json"
  runs "$own" "$behind" > "$work/answers/runs.json"
  runs "$(run 21 20:00:00 completed '"success"' mine)" > "$work/answers/build.json"
  echo '[]' > "$work/answers/pulls.json"
  files eve-interface/StorageLayout.cs eve-tests/GraphSchemaTests.cs eve-interface/Package.appxmanifest > "$work/answers/files.json"
}

answers; check "nobody ahead and the build passed takes the turn" "free" no
answers; runs "$own" "$ahead" > "$work/answers/runs.1.json"; check "a run ahead is waited for, then the turn is taken" "free" no
answers; runs "$own" "$ahead" > "$work/answers/runs.json"; check "a run ahead that never ends fails the step, named" "still behind theirs" no
answers; rm "$work/answers/runs.json"; check "a line GitHub does not answer is never read as free" "still behind unread" no
answers; runs "$own" "$(run 25 20:05:00 queued null mine)" > "$work/answers/runs.json"; check "a newer run on the branch replaces this one" "replaced by run 25" yes
answers; runs "$own" "$(run 25 20:05:00 queued null mine workflow_dispatch)" > "$work/answers/runs.json"; check "a run level branches started replaces this one" "replaced by run 25" yes
answers; echo '[{"number":7,"closed_at":"2026-12-23T20:05:00Z","merged_at":"2026-12-23T20:05:00Z"}]' > "$work/answers/pulls.json"; check "a merged pull request gives up the turn" "#7 merged" yes
answers; runs "$(run 21 20:00:00 completed '"failure"' mine)" > "$work/answers/build.json"; check "a failed build gives up the turn" "its build and test failed" yes
answers; runs "$(run 21 20:00:00 completed '"failure"' mine)" > "$work/answers/build.json"; runs "$own" "$ahead" > "$work/answers/runs.json"; check "a failed build gives up while still in line" "its build and test failed" yes
answers; runs "$(run 21 20:00:00 completed '"failure"' mine workflow_dispatch)" > "$work/answers/build.json"; check "a failed build level branches started gives up the turn" "its build and test failed" yes
answers; runs "$(run 21 20:00:00 in_progress null mine)" > "$work/answers/build.1.json"; check "a build still running at the front is waited for" "free" no
answers; runs "$(run 21 20:00:00 in_progress null mine)" > "$work/answers/build.json"; check "a build that never ends is named, not deployed over" "still behind its own build and test" no
answers; rm "$work/answers/build.json"; check "a build GitHub does not answer about is never read as passed" "still behind its own build and test" no
answers; runs "$(run 21 20:00:00 completed '"cancelled"' mine)" > "$work/answers/build.json"; check "a cancelled build is no verdict and the turn is taken" "free" no
answers; echo '{"workflow_runs":[]}' > "$work/answers/build.json"; check "a commit with no build of its own takes the turn" "free" no
manifest=eve-interface/Package.appxmanifest
answers; files eve-tests/A.cs README.md .claude/skills/a/SKILL.md tools/check-before-push.sh .github/workflows/level-branches.yml tools/hearth/deploy-hearth.ps1 "$manifest" > "$work/answers/files.json"; check "tests, notes, checks and Hearth's rebuild alone give up the turn" "changes nothing Deploy All publishes" yes
answers; files README.md .github/workflows/deploy-eve.yml > "$work/answers/files.json"; check "a change to the deploy workflow is tried" "free" no
answers; files README.md tools/publish-package.ps1 > "$work/answers/files.json"; check "a script Deploy All runs is tried" "free" no
answers; files README.md "$manifest 6" > "$work/answers/files.json"; check "a manifest changed beyond its build number is tried" "free" no
answers; rm "$work/answers/files.json"; check "files GitHub does not answer about are tried" "free" no

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
