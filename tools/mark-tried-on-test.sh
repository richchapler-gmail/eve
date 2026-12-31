#!/usr/bin/env bash
# Posts the commit status tried-on-test, the mark that says a commit was tried on the test copy: green with what was tried, or when it has nothing
# to publish; red when its try failed; pending when another branch was deploying to the copy in the same minutes, since what was tried is then neither's;
# and nothing at all when it was not tried, so a check that requires it keeps waiting.
# decision-a-commit-is-marked-tried-only-when-it-was-tried
# Usage: mark-tried-on-test.sh <owner/repo> <commit> <the job's status> <given up: true or empty> <nothing to publish: true or empty> <what the deploy said> <the run's address> [the copy of eve it was tried on, the first when left out]
set -euo pipefail

repository="$1"; commit="$2"; job="$3"; given_up="$4"; nothing_to_publish="$5"; said="$6"; address="$7"; copy="${8:-test}"

# Whoever else was deploying to the same copy while this run was, by name, or that GitHub did not say. Each copy has a lock, but a branch cut before it
# holds none and can go at the same moment: incident-two-branches-were-on-the-test-copy-at-once
deployed_alongside() {
  local own_run runs began run branch steps
  own_run=$(basename "$address")
  # A run cut before there were more copies names none, and was on the first.
  steps='[.jobs[] | select((if (.name | startswith("try on ")) then (.name | ltrimstr("try on ")) else "test" end) == "'"$copy"'") | .steps[]? | select(.name | endswith("actions/deploy-instance"))][0]'
  began=$(ask "actions/runs/$own_run/jobs" "$steps | .started_at // empty") && [ -n "$began" ] || { echo "somebody GitHub does not name"; return; }
  # Prod's runs are left out, since prod is another instance.
  runs=$(ask "actions/workflows/deploy-eve.yml/runs?per_page=50" ".workflow_runs[] | select(.head_branch != \"main\" and .id != $own_run and .updated_at > \"$began\") | \"\(.id) \(.head_branch)\"") \
    || { echo "somebody GitHub does not name"; return; }
  while read -r run branch; do
    [ -n "$run" ] || continue
    [ "$(ask "actions/runs/$run/jobs" "$steps | . != null and .started_at != null and .conclusion != \"skipped\" and (.completed_at == null or .completed_at > \"$began\")")" = false ] || { echo "$branch"; return; }
  done <<< "$runs"
}
# Asked three times, since one unanswered question would cost a whole try.
ask() {
  local look
  for look in 1 2 3; do gh api "repos/$repository/$1" --jq "$2" && return; sleep "${LOOK_AT_RUNS_SECONDS:-5}"; done
  return 1
}

state=""
if [ "$nothing_to_publish" = true ]; then
  state=success; words="nothing to publish"
elif [ "$given_up" != true ] && [ -s "$said" ]; then
  rows=$(grep -oE '[0-9]+ of [0-9]+ rows' "$said" | tail -1) || rows=""
  answered=$(grep -oE 'test answered [0-9]+ of [0-9]+' "$said" | tail -1 | sed 's/^test //') || answered=""
  if [ "$job" != success ]; then
    state=failure; words="failed on the test copy, ${rows:-no rows}, ${answered:-asked nothing}"
  # A deploy that says neither found no test copy or was not let ask it, which passes the job and tries nothing.
  elif [ -n "$rows" ] && [ -n "$answered" ]; then
    state=success; words="$rows, $answered"
    # A try may not write its copy's front door, so a tool the branch adds is first there once main writes it.
    if grep -qE '^Skipped: .* is left as main last wrote it.*; probe (Differs|Missing): ' "$said"; then words="$words, front door not tried"; fi
  fi
  if [ -n "$state" ]; then
    alongside=$(deployed_alongside)
    if [ -n "$alongside" ]; then state=pending; words="to be tried again, the copy was shared with ${alongside:0:80}"; fi
  fi
fi

if [ -z "$state" ]; then echo "tried-on-test: not marked, since it was not tried"; exit 0; fi
gh api -X POST "repos/$repository/statuses/$commit" -f state="$state" -f context=tried-on-test -f target_url="$address" -f description="$words" --silent
echo "tried-on-test: $state, $words"
