#!/usr/bin/env bash
# Waits until no other branch's deploy eve run that started before this one is still unfinished, so branches deploy to evetest one at a time
# in the order they were pushed; prod's runs on main are left out, since prod is another instance with its own queue.
# A run whose change no longer needs trying gives up its turn, writing given-up=true to its step's outputs.
# decision-branches-take-turns-on-the-test-instance
# Usage: wait-for-test-instance.sh <owner/repo> <this run's id>
set -euo pipefail

repository="$1"
own_run="$2"
# A wait costs nothing, so it is long, but with the deploy after it stays under the three hours below, past which later runs stop counting this one.
longest_wait_seconds="${WAIT_FOR_TEST_INSTANCE_SECONDS:-9000}"
# Two questions a look once its files are read and its build and test has finished, and GitHub answers a repository's workflows a thousand an hour, so eight waiting runs stay under it.
between_looks_seconds="${LOOK_AT_TEST_INSTANCE_SECONDS:-60}"

read -r own_created own_branch own_commit < <(gh api "repos/$repository/actions/runs/$own_run" --jq '"\(.created_at) \(.head_branch) \(.head_sha)"')
# A run left queued with no job for longer than any deploy takes is one GitHub lost, as three from December 20 and 21 were, and is not waited on.
oldest_counted=$(date -u -d "$own_created - 3 hours" +%Y-%m-%dT%H:%M:%SZ)
started=$(date +%s)
elapsed() { local seconds=$(( $(date +%s) - started )); printf '%d:%02d' $(( seconds / 60 )) $(( seconds % 60 )); }

# What Deploy All publishes nothing from: tests, notes, skills, workflows, the checks a worker runs and Hearth's rebuild, with the build number every branch changes.
# deploy-eve.yml is left out, since a change to it is proven only by running it.
publishes_nothing='[.files[] | select((.filename | test("^(eve-tests/|eve-documentation/|\\.claude/|tools/(check|wait)-[^/]*$|tools/hearth/|\\.github/workflows/)|\\.md$"))
  and .filename != ".github/workflows/deploy-eve.yml" | not) | select((.filename == "eve-interface/Package.appxmanifest" and .changes == 2) | not)] | length == 0'
nothing_to_try=""

# This commit's own build and test: running, failed, or settled, which is passed, cancelled or never started.
build=running

while true; do
  # A look GitHub does not answer leaves the verdict unread and is asked again, never read as passed.
  if [ "$build" = running ]; then
    build=$(gh api "repos/$repository/actions/workflows/build-and-test.yml/runs?head_sha=$own_commit&per_page=20" \
      --jq '.workflow_runs[0] | if . == null then "settled" elif .status != "completed" then "running" elif (.conclusion | IN("failure", "timed_out", "startup_failure")) then "failed" else "settled" end') || build=running
  fi

  if [ -z "$nothing_to_try" ]; then
    nothing_to_try=$(gh api "repos/$repository/compare/main...$own_commit" --jq "$publishes_nothing") || nothing_to_try=""
  fi

  # One question holds both the runs ahead of this one and a newer one on its own branch, since a run moving from pending to in progress between
  # a question for each status was in neither answer. A question GitHub does not answer is asked again, never read as nobody ahead.
  runs=$(gh api "repos/$repository/actions/workflows/deploy-eve.yml/runs?per_page=100" \
    --jq '.workflow_runs[] | select(.head_branch != "main") | [.id, .created_at, .status, (.conclusion // "none"), .event, .head_branch] | @tsv') || runs=""
  closed=$(gh api "repos/$repository/pulls?state=closed&head=${repository%%/*}:$own_branch&per_page=100" \
    --jq "[.[] | select(.closed_at > \"$own_created\")][0] | select(. != null) | \"#\(.number) \(if .merged_at then \"merged\" else \"closed\" end)\"") || closed=""

  # A newer commit alone does not replace this run, since its own test deploy may not have started; only a newer run does, a push's or level branches'.
  replaced=$(awk -F '\t' -v own="$own_run" -v branch="$own_branch" \
    '$6 == branch && $1 + 0 > own + 0 && $4 != "cancelled" && ($5 == "push" || $5 == "workflow_dispatch") { print "replaced by run " $1; exit }' <<< "$runs")
  not_needed="${closed:-$replaced}"
  [ -z "$not_needed" ] && [ "$build" = failed ] && not_needed="its build and test failed"
  [ -z "$not_needed" ] && [ "$nothing_to_try" = true ] && not_needed="it changes nothing Deploy All publishes"
  if [ -n "$not_needed" ]; then
    echo "::notice::Test instance: not deployed, $not_needed, elapsed $(elapsed)"
    echo "given-up=true" >> "${GITHUB_OUTPUT:-/dev/null}"
    exit 0
  fi

  # Every unfinished run on a branch created before this one and within three hours of it; a tie on the second goes to the lower run id.
  if [ -z "$runs" ]; then
    ahead="0 unread"
  else
    ahead=$(awk -F '\t' -v own="$own_run" -v created="$own_created" -v oldest="$oldest_counted" \
      '$3 != "completed" && $1 != own && $2 > oldest && ($2 < created || ($2 == created && $1 + 0 < own + 0)) { print $1 " " $6 }' <<< "$runs" | sort -u)
  fi

  # A turn is taken only on a commit whose build and test has finished, a few minutes at most, since code that fails it would be tried for nothing.
  [ -z "$ahead" ] && [ "$build" = running ] && ahead="$own_run its own build and test"

  if [ -z "$ahead" ]; then
    echo "Test instance: free, elapsed $(elapsed)"
    exit 0
  fi

  waited=$(( $(date +%s) - started ))
  if [ "$waited" -ge "$longest_wait_seconds" ]; then
    echo "::error::Test instance: still behind $(echo "$ahead" | cut -d ' ' -f 2- | paste -sd, - | sed 's/,/, /g'), elapsed $(elapsed)"
    exit 1
  fi

  echo "Test instance: behind $(echo "$ahead" | cut -d ' ' -f 2- | paste -sd, - | sed 's/,/, /g'), elapsed $(elapsed)"
  sleep "$between_looks_seconds"
done
