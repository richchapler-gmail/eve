#!/usr/bin/env bash
# Puts finished changes live, each in the very form it was tried. A pull request set to merge itself is finished; the lowest-numbered with no failed
# check is the front, or one whose description has a line that opens "Go first", and it is joined on main as it is with up to four behind it, tried
# once and moved to main whole: join-branches.sh.
# With more than one copy of eve to try on, the next is joined on top of the one on its way and tried beside it, so it is still what was tried when that
# one is live. Nobody moves up while every copy is taken or after a failed deploy of main, and nothing goes live until main's newest deploy has ended well;
# the next is tried meanwhile. A change on main that nothing deploys is deployed by this.
# A change to a workflow goes on its own branch instead, brought up to date with main here. Run in a full clone, whose working tree it changes.
# One eve has not approved takes no place in it: decision-the-line-takes-only-what-eve-approved
# decision-finished-changes-go-live-one-at-a-time, decision-finished-changes-are-tried-and-go-live-together, decision-finished-changes-take-whichever-copy-is-free
# Usage: level-branches.sh <owner/repo> [the one pull request to level, whatever the line holds] [the numbers to join, by spaces]
set -euo pipefail
shopt -s inherit_errexit

manifest=eve-interface/Package.appxmanifest
changelog=eve-documentation/CHANGELOG.md
# Longer than a build, a try and a merge take; past it a change at the front is passed over, so one that never finishes holds nobody.
on_its_way_seconds=2700
# How long GitHub has to start the deploy of a merge before the line does, and how long the line's own start has to show before it is an error.
merge_unpublished_seconds=180
start_must_show_seconds=600
# How long main's own build and deploy are watched: each takes about four minutes, and one that failed is run again once.
see_through_seconds=1500
# The commit status on main that says so.
started_by_the_line=started-by-the-line

# Read before anything is checked out, as this file is.
source "$(dirname "${BASH_SOURCE[0]}")/join-branches.sh"

# What main's newest deploy did, as main_is: live, deploying, unread, unpublished when it holds nothing of main's newest change, or how it ended.
look_at_main() {
  local newest status conclusion commit since
  newest=$(gh api "repos/$repository/actions/workflows/deploy-eve.yml/runs?branch=main&per_page=1" \
    --jq '.workflow_runs[0] | select(. != null) | "\(.status) \(.conclusion // "none") \(.head_sha)"') || newest=""
  if [ -z "$newest" ]; then main_is=unread; return; fi
  read -r status conclusion commit <<< "$newest"
  since=$(git diff --name-only "$commit" origin/main) || since="unread"
  if [ "$status" != completed ]; then main_is=deploying
  # The paths are the ones deploy-eve.yml starts nothing for. Asked before how it ended, since a fix merged after a failed deploy needs its own.
  elif [ -n "$since" ] && grep -qvE '^eve-documentation/|\.md$' <<< "$since"; then main_is=unpublished
  elif [ "$conclusion" != success ]; then main_is="$conclusion"
  else main_is=live
  fi
}

# Starts main's build and its deploy, and marks its commit so no later look starts them again.
start_main() {
  gh api -X POST "repos/$repository/actions/workflows/build-and-test.yml/dispatches" -f ref=main
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref=main
  gh api -X POST "repos/$repository/statuses/$1" -f state=success -f context="$started_by_the_line" -f description="main's build and deploy, started by level branches" --silent
}

# Stays with a build and a deploy of main this started until both have ended, runs a failed one again once, and then looks at the line afresh. GitHub wakes
# nothing when a run its own token started ends, so rerun failed on main, this workflow and pull requests to logs would all sleep through it:
# platform-github-wakes-no-workflow-for-a-run-its-own-token-started
see_main_through() {
  local commit="$1" began workflow id status conclusion attempt going asked=""
  began=$(date +%s)
  while :; do
    sleep "${LOOK_AT_MAIN_SECONDS:-20}"
    going=""
    for workflow in deploy-eve build-and-test; do
      read -r id status conclusion attempt <<< "$(gh api "repos/$repository/actions/workflows/$workflow.yml/runs?branch=main&head_sha=$commit&per_page=1" \
        --jq '.workflow_runs[0] | select(. != null) | "\(.id) \(.status) \(.conclusion // "none") \(.run_attempt)"' || true)"
      if [ "$status" != completed ]; then going="$going $workflow"; continue; fi
      [ "$conclusion" = failure ] && [ "$attempt" = 1 ] || continue
      # Asked for once: GitHub's list may still show the first attempt a while, and it refuses a second ask.
      if [[ " $asked " == *" $id "* ]]; then going="$going $workflow"; continue; fi
      # Never once main has moved past it, since that would put older code back live.
      git fetch --quiet origin
      if [ "$(git rev-parse origin/main)" != "$commit" ]; then echo "main's $workflow failed, and main has moved past it: left alone"; continue; fi
      asked="$asked $id"
      if ! gh api -X POST "repos/$repository/actions/runs/$id/rerun-failed-jobs" --silent; then echo "::warning::main's $workflow failed, and GitHub would not run it again"; continue; fi
      echo "::warning::main's $workflow failed on its first attempt: its failed jobs are running again"; going="$going $workflow"
    done
    [ -z "$going" ] && break
    if [ $(( $(date +%s) - began )) -ge "$see_through_seconds" ]; then echo "::warning::main:$going still going after $(( see_through_seconds / 60 )) minutes, no longer watched"; break; fi
  done
  # Started, not called, so what is looked at next is read with main's own newest scripts.
  gh api -X POST "repos/$repository/actions/workflows/level-branches.yml/dispatches" -f ref=main
  gh api -X POST "repos/$repository/actions/workflows/pull-requests-to-logs.yml/dispatches" -f ref=main
}

# Puts main's newest change live when GitHub started no deploy for it, as a mark in a commit's words makes it do:
# decision-a-merge-nothing-deploys-is-started-by-the-line
start_main_if_nobody_did() {
  local tip merged started
  tip=$(git rev-parse origin/main)
  merged=$(git log -1 --format=%ct origin/main)
  started=$(gh api "repos/$repository/commits/$tip/status" --jq "[.statuses[] | select(.context == \"$started_by_the_line\") | .created_at | fromdateiso8601] | first // empty")
  if [ -n "$started" ]; then
    [ $(( $(date +%s) - started )) -lt "$start_must_show_seconds" ] && return
    echo "::error::main's newest change ${tip:0:8} is not live: its deploy was started by hand and GitHub shows none"; return 1
  fi
  # A run just made is not in the list for a few seconds, so it is looked for until it should have shown, and at least once more.
  while :; do
    sleep "${LOOK_AT_MAIN_SECONDS:-15}"
    look_at_main
    [ "$main_is" = unpublished ] || return 0
    [ $(( $(date +%s) - merged )) -ge "$merge_unpublished_seconds" ] && break
  done
  git fetch --quiet origin
  if [ "$(git rev-parse origin/main)" != "$tip" ]; then echo "main moved while its deploy was looked for"; return; fi
  start_main "$tip"
  echo "::warning::main's newest change ${tip:0:8} had no deploy $(( ($(date +%s) - merged) / 60 )) minutes after it was made, so the line started it"
  see_main_through "$tip"
}

# The commit's failed checks, by name; this script's own workflow says nothing about the change.
failed_checks() {
  {
    gh api "repos/$repository/commits/$1/check-runs?per_page=100" \
      --jq '.check_runs[] | select((.conclusion | IN("failure", "timed_out", "startup_failure")) and (.name | IN("level-branches", "start-the-line") | not)) | .name'
    gh api "repos/$repository/commits/$1/status" --jq '.statuses[] | select(.state == "failure" or .state == "error") | .context'
  } | sort -u | paste -sd, - | sed 's/,/, /g'
}

# What a commit's branch itself changes, its lines by file and in their order, so bringing main in reads the same wherever they now stand. The build number and
# the changelog are left out, since every push writes them anew and neither changes what eve does.
own_lines() {
  local base
  base=$(git merge-base origin/main "$1")
  git diff --no-renames --binary -U0 "$base" "$1" -- . ":(exclude)$changelog" \
    | awk '/^diff --git / { file = $0; next } /^(@@|index )/ { next } { print file "\t" $0 }' \
    | sed -E "\\#^diff --git a/$manifest#s/Version=\"1\.[0-9.]+\"/Version=/"
}

# Every word of approval since a time, "<pull request> <the comment's first line>", oldest first, in one request for the whole line: one for each finished
# change at every look would pass what GitHub allows a workflow in an hour. Only the repository's owner is read, since anyone may comment.
words_of_approval() {
  gh api "repos/$repository/issues/comments?sort=created&direction=asc&since=$1&per_page=100" \
    --jq '.[] | select(.author_association == "OWNER") | select(.body | test("^(Not a|A)pproved by eve:")) | "\(.issue_url | split("/") | last) \(.body | split("\n")[0])"' --paginate
}

# Whether eve approved what a commit holds: her newest comment on the pull request opens "Approved by eve:" and the commit she read, and the branch's own
# lines are still the ones they were there. "Not approved by eve:" takes it back.
is_approved() {
  local number="$1" branch="$2" commit="$3" said approved then_lines now_lines
  said=$(awk -v number="$number" '$1 == number { sub(/^[0-9]+ /, ""); last = $0 } END { print last }' <<< "$4")
  if [[ ! "$said" =~ ^Approved\ by\ eve:\ ([0-9a-f]{8,40})([^0-9a-f]|$) ]]; then echo "#$number $branch: finished, and waits for eve's approval"; return 1; fi
  approved="${BASH_REMATCH[1]}"
  if git merge-base --is-ancestor "$approved" "$commit" 2>/dev/null \
    && then_lines=$(own_lines "$approved") && now_lines=$(own_lines "$commit") && [ "$then_lines" = "$now_lines" ]; then return 0; fi
  echo "#$number $branch: changed since eve approved ${approved:0:8}, so it waits for her again"; return 1
}

# Whether a branch's own newest commit has a try waiting its turn or deploying, as one leveled here or started by hand has; a third argument is a run
# not to count.
try_is_going() {
  local going
  going=$(gh api "repos/$repository/actions/workflows/deploy-eve.yml/runs?branch=$1&per_page=10" \
    --jq ".workflow_runs[] | select(.head_sha == \"$2\" and .status != \"completed\") | .id") || return 0
  [ -n "${3:-}" ] && going=$(grep -vxF "$3" <<< "$going" || true)
  [ -n "$going" ]
}

# Starts a commit's try again when its last one shared the test copy with another branch, which its mark says: neither passed nor failed. The run that
# wrote the mark is not counted as going, since it is the one waking this and has not ended yet.
try_again_if_shared() {
  local shared
  shared=$(gh api "repos/$repository/commits/$2/status" --jq '.statuses[] | select(.context == "tried-on-test" and .state == "pending") | .target_url // "unread"') || return 0
  if [ -z "$shared" ] || try_is_going "$1" "$2" "$(basename "$shared")"; then return 0; fi
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref="$1"
  echo "$1: its try shared the test copy with another branch, so it is tried again"
}

# Starts a branch's build and its try, in that order, since the try waits on the build and finds it by its commit.
start_try() {
  gh api -X POST "repos/$repository/actions/workflows/build-and-test.yml/dispatches" -f ref="$1"
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref="$1"
}

# Levels one branch and sets outcome: leveled, level when it is on its way, or left for its own run. Not its exit code, since a caller that tests one
# turns off set -e inside.
level() {
  local number="$1" branch="$2" stage conflicts build title marks
  git checkout --quiet -B "$branch" "origin/$branch"
  # A branch already holding main makes no merge; one its worker pushed so has had no try, since a push starts none, and only a try leaves a mark.
  if git merge-base --is-ancestor origin/main HEAD; then
    marks=$(gh api "repos/$repository/commits/$(git rev-parse HEAD)/status" --jq '.statuses[].context') || marks=unread
    if [ -n "$marks" ] || try_is_going "$branch" "$(git rev-parse HEAD)"; then echo "#$number $branch: already level with main"; outcome=level; return; fi
    start_try "$branch"
    echo "#$number $branch: already level with main, build and test and test deploy started"; outcome=leveled; return
  fi
  stage=0
  if ! git merge --no-ff --no-commit --quiet origin/main >/dev/null 2>&1; then
    conflicts=$(git diff --name-only --diff-filter=U)
    if [ "$conflicts" != "$manifest" ]; then
      git merge --abort
      echo "::warning::#$number $branch: conflicts beyond the version, left for its run: $(echo $conflicts | tr '\n' ' ')"; outcome=left; return
    fi
    # Settled only when the two manifests differ in nothing but the version, since main's file is taken whole.
    if ! cmp --silent <(git show ":2:$manifest" | without_version) <(git show ":3:$manifest" | without_version); then
      git merge --abort
      echo "::warning::#$number $branch: the manifest differs beyond its version, left for its run"; outcome=left; return
    fi
    stage=3
  fi
  build=$(build_at "$(this_minute)")
  git show ":$stage:$manifest" | stamp "$build" > "$manifest"
  git add "$manifest"
  join_changelog origin/main HEAD
  git commit --quiet -m "Merge main into $branch, build $build"
  if ! git push --quiet origin "$branch"; then
    echo "::warning::#$number $branch: the push was refused, the branch moved meanwhile; left for its run"; outcome=left; return
  fi
  title=$(gh api "repos/$repository/pulls/$number" --jq .title | sed -E "s/\(build 1\.[0-9.]+\)/(build $build)/")
  gh api -X PATCH "repos/$repository/pulls/$number" -f title="$title" --silent
  start_try "$branch"
  echo "#$number $branch: leveled with main, build $build, build and test and test deploy started"
  outcome=leveled
}

# Sends the front of the line to its try: joined on main with what may go beside it, or on its own branch when it changes a workflow.
move_up() {
  local failed age number branch commit refused=""
  if main_refuses; then refused=yes; echo "Nothing is joined: main refused the last joined branch"; fi

  # One with a try of its own on main as it is, going or passed, is merged by GitHub itself and moves main, so whoever is ahead of it waits too.
  while read -r number branch commit <&3; do
    if git merge-base --is-ancestor origin/main "$commit" && [ $(( $(date +%s) - $(git log -1 --format=%ct "$commit") )) -lt "$on_its_way_seconds" ] \
      && { try_is_going "$branch" "$commit" || has_passed "$commit" tried-on-test; } && [ -z "$(failed_checks "$commit")" ]; then
      echo "#$number $branch: on its way, so the rest wait"; return
    fi
  done 3<<< "$pulls"

  while read -r number branch commit <&3; do
    if [ -n "$named" ] && ! grep -qw "$number" <<< "$named"; then continue; fi
    failed=$(failed_checks "$commit")
    if [ -n "$failed" ]; then echo "::warning::#$number $branch: stepped over, failed $failed"; continue; fi
    if [[ "$sent_back" == *"$commit"* ]]; then continue; fi
    if { [ -n "$refused" ] || changes_a_workflow "$commit"; } && [ "$stacked" -gt 0 ]; then echo "#$number $branch: waits until what is on its way is live, and the rest behind it"; return; fi
    if [ -z "$refused" ] && ! changes_a_workflow "$commit"; then
      if is_building "$commit"; then echo "#$number $branch: its build has not finished, so the next moves up"; continue; fi
      choose_group "$number $branch $commit" "$named"
      if goes_with_nothing_beside "$alone" && [ "$stacked" -gt 0 ]; then echo "#$number $branch: waits until what is on its way is live, and the rest behind it"; return; fi
      join_group
      [ "$joined_count" -ge 1 ] && return
      continue
    fi
    # GitHub merges it by itself the moment it passes, so it starts only once what is live is known to be good.
    if [ "$main_is" != live ]; then echo "#$number $branch: waits until main's deploy has ended, and the rest behind it"; return; fi
    level "$number" "$branch"
    [ "$outcome" = leveled ] && return
    if [ "$outcome" = level ]; then
      age=$(( $(date +%s) - $(git log -1 --format=%ct "origin/$branch") ))
      if [ "$age" -lt "$on_its_way_seconds" ]; then echo "#$number $branch: on its way, so the rest wait"; try_again_if_shared "$branch" "$(git rev-parse "origin/$branch")"; return; fi
      echo "::warning::#$number $branch: passed over, not merged after $((age / 60)) minutes"
    fi
  done 3<<< "$pulls"
}

# Whether another change may start now, which says why when none may: a copy of eve is free, and no more wait to go live than there are copies.
has_room() {
  local copies
  copies=$(copies_of_eve | grep -c .)
  if [ -n "$held" ]; then echo "Nobody moves up: $held"; return 1; fi
  if [ "$on_their_way" -ge "$copies" ]; then echo "$(sed '/^$/d; s/ .*//' <<< "$going" | paste -sd, - | sed 's/,/, /g'): on its way, so the rest wait"; return 1; fi
  if [ "$stacked" -gt "$copies" ]; then echo "$stacked wait to go live, so the rest wait"; return 1; fi
}

# Puts a change, or a group, on each copy of eve that is free, looking at the line afresh after each; its caller has looked at it.
fill_copies() {
  local branch commit finished="$pulls" joined_count=0
  while read -r branch commit; do [ -z "$commit" ] || try_again_if_shared "$branch" "$commit"; done <<< "$going"
  while has_room; do
    pulls=$(awk 'NR == FNR { taken[$1]; next } !($1 in taken)' <(echo "$in_line") - <<< "$finished")
    [ -n "$pulls" ] || return 0
    joined_count=0
    move_up
    pulls="$finished"
    [ "$joined_count" -ge 1 ] || return 0
    look_at_joined
  done
}

# Read whole before it runs, since checking out a branch replaces this file.
main() {
  repository="$1"
  scratch=$(mktemp)
  changelog_joiner=$(mktemp); cp "$(dirname "${BASH_SOURCE[0]}")/join-changelog.py" "$changelog_joiner"
  local one_pull="${2:-}" named="${3:-}" pulls reason landed started group alone="" joined_state joined_branch joined_commit joined_base joined_count sent_back=""
  local number branch commit finished approvals
  local join_base on_their_way stacked going in_line held
  git fetch --quiet origin

  if [ -n "$one_pull" ]; then
    pulls=$(gh api "repos/$repository/pulls/$((10#$one_pull))" \
      --jq "select(.state == \"open\" and .base.ref == \"main\" and .head.repo.full_name == \"$repository\") | \"\(.number) \(.head.ref)\"")
    [ -z "$pulls" ] && { echo "#$one_pull: not an open pull request of this repository"; return; }
    level ${pulls}
    return
  fi

  pulls=$(gh api "repos/$repository/pulls?state=open&base=main&per_page=100" \
    --jq "[.[] | select(.draft == false and .auto_merge != null and .head.repo.full_name == \"$repository\")]
      | sort_by([((.body // \"\") | split(\"\n\") | any(ascii_downcase | startswith(\"go first\")) | not), .number])[] | \"\(.number) \(.head.ref) \(.head.sha) \(.created_at)\"")
  # Before the line is looked at, since the last change to go in may have nobody behind it.
  look_at_main
  if [ "$main_is" = unpublished ]; then start_main_if_nobody_did; fi
  if [ -z "$pulls" ]; then echo "Nobody is set to merge itself"; return; fi
  finished="$pulls"; pulls=""
  if ! approvals=$(words_of_approval "$(cut -d' ' -f4 <<< "$finished" | sort | head -1)"); then
    echo "Nobody moves up: what eve approved could not be read from GitHub, and the next look tries again"; return
  fi
  while read -r number branch commit _ <&3; do
    if is_approved "$number" "$branch" "$commit" "$approvals"; then pulls="$pulls${pulls:+$'\n'}$number $branch $commit"; fi
  done 3<<< "$finished"
  if [ -z "$pulls" ]; then echo "Nobody in the line is approved"; return; fi
  case "$main_is" in
    # The next try is built on main as it now stands, so it need not wait for main's deploy; only going live does.
    live|deploying) reason="" ;;
    unread) reason="main's newest deploy could not be read" ;;
    unpublished) reason="main's deploy has not started yet" ;;
    *) reason="main's newest deploy ended $main_is; a fix is leveled by Run workflow with its number" ;;
  esac
  if [ -n "$reason" ]; then echo "Nobody moves up: $reason"; return; fi

  look_at_joined
  if [ "$joined_state" = tried ] && [ "$main_is" = deploying ]; then echo "$joined_branch: passed, and waits until main's deploy has ended"
  elif [ "$joined_state" = tried ]; then
    land_joined
    [ "$(git rev-parse origin/main)" = "$joined_commit" ] || return 0
    # The next is on a test copy while this one goes live, which takes main about four minutes.
    landed=$(members_of "$joined_commit" "$joined_base")
    pulls=$(awk 'NR == FNR { landed[$1]; next } !($1 in landed)' <(echo "$landed") - <<< "$pulls")
    main_is=deploying
    # Its own failure must not leave main unwatched. Apart from the test of it, since one tested where it runs would go on past an error.
    if [ -n "$pulls" ]; then
      set +e; ( set -e; look_at_joined; fill_copies ); started=$?; set -e
      [ "$started" = 0 ] || echo "::warning::The next in line could not be started; the look after main's deploy tries again"
    fi
    see_main_through "$joined_commit"
    return
  fi

  fill_copies
}

main "$@"; exit
