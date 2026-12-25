#!/usr/bin/env bash
# Waits until a copy of eve is free for this run and says which, so changes are tried side by side and never two on one copy: a branch about to go live,
# the one level branches started, goes ahead of every run somebody started by hand and still waiting, and the rest go in the order they were started.
# Prod's runs on main are left out, since prod is another instance. Two that choose one copy in the same second are kept apart by its lock in deploy-eve.yml.
# The copy is written to its step's outputs as copy=test02. A run whose change no longer needs trying gives up its turn, writing given-up=true instead, and
# nothing-to-publish=true when that is why.
# decision-branches-take-turns-on-the-test-instance, decision-finished-changes-take-whichever-copy-is-free
# Usage: wait-for-test-instance.sh <owner/repo> <this run's id> [the copies it may be tried on, by spaces; the first alone when left out, as a branch cut
# before there were more leaves it]
set -euo pipefail

repository="$1"
own_run="$2"
copies="${3:-test}"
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
# Where another run is: waiting, over once its try has ended or it gave up its turn, or the copy it is on, whether deploying or behind that copy's lock.
# A run of a branch cut before there were more copies has one job, and is on the first. One GitHub does not answer about is unread.
where_is() {
  gh api "repos/$repository/actions/runs/$1/jobs" --jq '
    def waited: any(.steps[]?; .name == "wait for the test instance" and .status == "completed");
    ([.jobs[] | select(.name | startswith("try on"))][0]) as $try | ([.jobs[] | select(.name == "deploy-evetest")][0]) as $before
    | if $try != null then (if $try.status == "completed" then "over" else ($try.name | ltrimstr("try on ")) end)
      elif $before != null then (if $before.status == "completed" then "over" elif ($before | waited) then "test" else "waiting" end)
      else "waiting" end' || echo unread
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
  # Those of this run's own kind that came before it, by hand or about to go live; a tie on the second goes to the lower run id. Nobody
  # else in line reaches awk as one blank line, which is nobody.
  ahead=$(awk -F '\t' -v own="$own_run" -v created="$own_created" -v starter="$own_starter" -v line="$the_line" \
    '$1 != "" && ($5 == line) == (starter == line) && ($2 < created || ($2 == created && $1 + 0 < own + 0)) { print $1 " " $6 }' <<< "$others" | sort -u)
  [ -z "$runs" ] && ahead="0 unread"

  # As many ahead of its own kind as there are copies take them all, so nobody is asked where they are until fewer are.
  if [ -n "$runs" ] && [ "$(grep -c . <<< "$ahead")" -lt "$(wc -w <<< "$copies")" ]; then
    # One tried by hand waits for its own build, since code that fails it would be tried for nothing. One about to go live is tried beside it: each change
    # in it was built before it was joined, and main takes only a commit that passed both.
    if [ "$build" = running ] && [ "$own_starter" != "$the_line" ]; then ahead="$own_run its own build and test"
    else
      # Everybody else of its kind ahead and still waiting takes a free copy first, and one started by hand lets every one about to go live do so too.
      free="$copies"; before=0; taken=""
      while IFS=$'\t' read -r other_run _ _ _ other_starter other_branch _; do
        [ -n "$other_run" ] || continue
        place=$(where_is "$other_run")
        case "$place" in
          over) ;;
          unread) free=""; taken="$taken$other_run $other_branch"$'\n'; break ;;
          waiting)
            if grep -q "^$other_run " <<< "$ahead" || { [ "$other_starter" = "$the_line" ] && [ "$own_starter" != "$the_line" ]; }; then
              before=$((before + 1)); taken="$taken$other_run $other_branch"$'\n'
            fi ;;
          *) free=$(tr ' ' '\n' <<< "$free" | grep -vxF "$place" | paste -sd' ' || true); taken="$taken$other_run $other_branch"$'\n' ;;
        esac
      done <<< "$others"
      copy=$(tr ' ' '\n' <<< "$free" | sed -n "$((before + 1))p")
      ahead=""
      [ -n "$copy" ] || ahead="${taken%$'\n'}"
    fi
    # One about to go live looks twice, since a run by hand that has just taken its turn shows as waiting for a few seconds more.
    if [ -z "$ahead" ]; then
      clear_looks=$((clear_looks + 1))
      if [ "$own_starter" = "$the_line" ] && [ "$clear_looks" -lt 2 ] && awk -F '\t' -v line="$the_line" '$1 != "" && $5 != line { found = 1 } END { exit !found }' <<< "$others"; then ahead="$own_run its second look"; fi
    else
      clear_looks=0
    fi
  fi

  if [ -z "$ahead" ]; then
    echo "copy=$copy" >> "${GITHUB_OUTPUT:-/dev/null}"
    echo "Test instance: $copy is free, elapsed $(elapsed)"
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
