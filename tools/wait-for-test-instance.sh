#!/usr/bin/env bash
# Waits for this run's turn on evetest, so branches deploy to it one at a time: a branch about to go live, the one level branches started, goes
# ahead of every run somebody started by hand and still waiting, and the rest go in the order they were started. Prod's runs on main are left out,
# since prod is another instance.
# A run whose change no longer needs trying gives up its turn, writing given-up=true to its step's outputs, and nothing-to-publish=true when that is why.
# decision-branches-take-turns-on-the-test-instance
# Usage: wait-for-test-instance.sh <owner/repo> <this run's id>
set -euo pipefail

repository="$1"
own_run="$2"
# A wait costs nothing, so it is long, but with the deploy after it stays under the three hours below, past which later runs stop counting this one.
longest_wait_seconds="${WAIT_FOR_TEST_INSTANCE_SECONDS:-9000}"

read -r own_created own_branch own_commit own_starter < <(gh api "repos/$repository/actions/runs/$own_run" --jq '"\(.created_at) \(.head_branch) \(.head_sha) \(.actor.login)"')
# Level branches starts its tries by GitHub's own name; a try by hand has a person's, whatever branch it is on.
the_line="github-actions[bot]"
# Two questions a look, and a few more at the front, and GitHub answers a repository's workflows a thousand an hour, so eight waiting runs stay under it.
# The line has one try waiting at a time and everybody behind it, so it looks more often.
between_looks_seconds="${LOOK_AT_TEST_INSTANCE_SECONDS:-$([ "$own_starter" = "$the_line" ] && echo 30 || echo 75)}"
# A run left queued with no job for longer than any deploy takes is one GitHub lost, as three from December 20 and 21 were, and is not waited on.
oldest_counted=$(date -u -d "$own_created - 3 hours" +%Y-%m-%dT%H:%M:%SZ)
started=$(date +%s)
elapsed() { local seconds=$(( $(date +%s) - started )); printf '%d:%02d' $(( seconds / 60 )) $(( seconds % 60 )); }

# What Deploy All publishes nothing from: tests, notes, skills, workflows, the checks a worker runs, Hearth's rebuild and eve-service, which each machine
# builds from main itself and only GitHub's Windows build can prove, with the build number every branch changes.
# deploy-eve.yml is left out, since a change to it is proven only by running it.
publishes_nothing='[.files[] | select((.filename | test("^(eve-tests/|eve-documentation/|eve-service/|\\.claude/|tools/(check|join|level|mark|wait)-[^/]*$|tools/hearth/|\\.github/workflows/)|\\.md$"))
  and .filename != ".github/workflows/deploy-eve.yml" | not) | select((.filename == "eve-interface/Package.appxmanifest" and .changes == 2) | not)] | length == 0'
nothing_to_try=""

# A commit's build and test: running, failed, or settled, which is passed, cancelled or never started. One GitHub does not answer about is running.
build_of() {
  local verdict
  verdict=$(gh api "repos/$repository/actions/workflows/build-and-test.yml/runs?head_sha=$1&per_page=20" \
    --jq '.workflow_runs[0] | if . == null then "settled" elif .status != "completed" then "running" elif (.conclusion | IN("failure", "timed_out", "startup_failure")) then "failed" else "settled" end') || verdict=running
  echo "$verdict"
}
# Whether another run has left its wait and is deploying; one GitHub does not answer about is.
is_deploying() {
  local waiting
  waiting=$(gh api "repos/$repository/actions/runs/$1/jobs" \
    --jq '[.jobs[].steps[]? | select(.name == "wait for the test instance" and .status == "completed")] | length == 0') || return 0
  [ "$waiting" != true ]
}

build=running
clear_looks=0

while true; do
  # Asked until it has a verdict, so a look GitHub does not answer is asked again, never read as passed.
  [ "$build" = running ] && build=$(build_of "$own_commit")

  if [ -z "$nothing_to_try" ]; then
    nothing_to_try=$(gh api "repos/$repository/compare/main...$own_commit" --jq "$publishes_nothing") || nothing_to_try=""
  fi

  # One question holds both the runs ahead of this one and a newer one on its own branch, since a run moving from pending to in progress between
  # a question for each status was in neither answer. A question GitHub does not answer is asked again, never read as nobody ahead.
  runs=$(gh api "repos/$repository/actions/workflows/deploy-eve.yml/runs?per_page=100" \
    --jq '.workflow_runs[] | select(.head_branch != "main") | [.id, .created_at, .status, (.conclusion // "none"), (.actor.login // "none"), .head_branch, .head_sha] | @tsv') || runs=""
  closed=$(gh api "repos/$repository/pulls?state=closed&head=${repository%%/*}:$own_branch&per_page=100" \
    --jq "[.[] | select(.closed_at > \"$own_created\")][0] | select(. != null) | \"#\(.number) \(if .merged_at then \"merged\" else \"closed\" end)\"") || closed=""

  # A newer commit alone does not replace this run, since its own test deploy may not have started; only a newer run does, whoever started it.
  replaced=$(awk -F '\t' -v own="$own_run" -v branch="$own_branch" \
    '$6 == branch && $1 + 0 > own + 0 && $4 != "cancelled" { print "replaced by run " $1; exit }' <<< "$runs")
  not_needed="${closed:-$replaced}"
  # A joined branch goes live only on the main it was made from. Any other branch's try still tells its worker something, so it keeps its turn.
  if [ -z "$not_needed" ] && [[ "$own_branch" == *-joined ]]; then
    moved=$(gh api "repos/$repository/compare/main...$own_commit" --jq '.behind_by > 0') || moved=""
    [ "$moved" = true ] && not_needed="main has moved past it"
  fi
  [ -z "$not_needed" ] && [ "$build" = failed ] && not_needed="its build and test failed"
  [ -z "$not_needed" ] && [ "$nothing_to_try" = true ] && not_needed="it changes nothing Deploy All publishes"
  if [ -n "$not_needed" ]; then
    echo "::notice::Test instance: not deployed, $not_needed, elapsed $(elapsed)"
    echo "given-up=true" >> "${GITHUB_OUTPUT:-/dev/null}"
    [ "$nothing_to_try" = true ] && echo "nothing-to-publish=true" >> "${GITHUB_OUTPUT:-/dev/null}"
    exit 0
  fi

  # Every other unfinished run on a branch, but one created more than three hours before this one.
  others=$(awk -F '\t' -v own="$own_run" -v oldest="$oldest_counted" '$3 != "completed" && $1 != own && $2 > oldest' <<< "$runs")
  # Those of this run's own kind that came before it, by hand or about to go live; a tie on the second goes to the lower run id.
  ahead=$(awk -F '\t' -v own="$own_run" -v created="$own_created" -v starter="$own_starter" -v line="$the_line" \
    '($5 == line) == (starter == line) && ($2 < created || ($2 == created && $1 + 0 < own + 0)) { print $1 " " $6 }' <<< "$others" | sort -u)
  [ -z "$runs" ] && ahead="0 unread"

  # A turn is taken only on a commit whose build and test has finished, a few minutes at most, since code that fails it would be tried for nothing.
  [ -z "$ahead" ] && [ "$build" = running ] && ahead="$own_run its own build and test"

  # At the front, the other kind is looked at: one started by hand lets one about to go live past once its build has finished, and that one waits
  # only for a deploy already started. It looks twice, since a run that has just taken its turn shows as waiting for a few seconds more.
  if [ -z "$ahead" ]; then
    other_kind=$(awk -F '\t' -v starter="$own_starter" -v line="$the_line" '$1 != "" && ($5 == line) != (starter == line) { print $1 " " $6 " " $7 }' <<< "$others")
    while read -r other_run other_branch other_commit; do
      [ -z "$other_run" ] && continue
      if [ "$own_starter" = "$the_line" ]; then
        is_deploying "$other_run" || continue
      else
        [ "$(build_of "$other_commit")" = running ] && continue
      fi
      ahead="$other_run $other_branch"
      break
    done <<< "$other_kind"
    if [ -z "$ahead" ]; then
      clear_looks=$((clear_looks + 1))
      [ "$own_starter" = "$the_line" ] && [ -n "$other_kind" ] && [ "$clear_looks" -lt 2 ] && ahead="$own_run its second look"
    else
      clear_looks=0
    fi
  fi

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
