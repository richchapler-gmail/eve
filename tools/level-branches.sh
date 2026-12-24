#!/usr/bin/env bash
# Brings the one finished change at the front of the line up to date with main, so changes go live one at a time and each in the form it was tried.
# The front is the lowest-numbered pull request set to merge itself that has no failed check; nobody moves up while another is on its way or
# until main's newest deploy has succeeded. Run in a full clone of the repository, whose working tree it changes.
# When others behind the front are finished too and keep apart from it, they are joined and go as one: join-branches.sh.
# decision-finished-changes-go-live-one-at-a-time, decision-finished-changes-are-tried-and-go-live-together
# Usage: level-branches.sh <owner/repo> [the one pull request to level, whatever the line holds] [the numbers to join, by spaces]
set -euo pipefail
shopt -s inherit_errexit

manifest=eve-interface/Package.appxmanifest
changelog=eve-documentation/CHANGELOG.md
# Longer than a build, a try and a merge take; past it a change at the front is passed over, so one that never finishes holds nobody.
on_its_way_seconds=2700

# Read before anything is checked out, as this file is.
source "$(dirname "${BASH_SOURCE[0]}")/join-branches.sh"

# Why main is not ready for another change, or nothing when it is.
main_not_ready() {
  local newest status conclusion commit since
  newest=$(gh api "repos/$repository/actions/workflows/deploy-eve.yml/runs?branch=main&per_page=1" \
    --jq '.workflow_runs[0] | select(. != null) | "\(.status) \(.conclusion // "none") \(.head_sha)"') || newest=""
  if [ -z "$newest" ]; then echo "main's newest deploy could not be read"; return; fi
  read -r status conclusion commit <<< "$newest"
  since=$(git diff --name-only "$commit" origin/main) || since="unread"
  if [ "$status" != completed ]; then echo "main is still deploying"
  elif [ "$conclusion" != success ]; then echo "main's newest deploy ended $conclusion; a fix is leveled by Run workflow with its number"
  # The deploy of a merge just made is not in the list for a few seconds; the paths are the ones deploy-eve.yml starts nothing for.
  elif [ -n "$since" ] && grep -qvE '^eve-documentation/|\.md$' <<< "$since"; then echo "main's deploy has not started yet"
  fi
}

# The commit's failed checks, by name; this script's own workflow says nothing about the change.
failed_checks() {
  {
    gh api "repos/$repository/commits/$1/check-runs?per_page=100" \
      --jq '.check_runs[] | select((.conclusion | IN("failure", "timed_out", "startup_failure")) and .name != "level-branches") | .name'
    gh api "repos/$repository/commits/$1/status" --jq '.statuses[] | select(.state == "failure" or .state == "error") | .context'
  } | sort -u | paste -sd, - | sed 's/,/, /g'
}

# Levels one branch and sets outcome: leveled, level when it needs nothing and is on its way, or left for its own run. Not its exit code, since a
# caller that tests one turns off set -e inside.
level() {
  local number="$1" branch="$2" stage conflicts mergeable build title
  git checkout --quiet -B "$branch" "origin/$branch"
  # A branch already holding main makes no merge, so there is nothing to abort.
  if git merge-base --is-ancestor origin/main HEAD; then echo "#$number $branch: already level with main"; outcome=level; return; fi
  stage=0
  if git merge --no-ff --no-commit --quiet origin/main >/dev/null 2>&1; then
    # GitHub does not read .gitattributes' union join, so a merge clean here can still be a changelog conflict there; its own word decides.
    # platform-github-does-not-join-the-changelog-by-union
    # Null while GitHub is still working it out, a few seconds after main moves.
    for _ in 1 2 3; do
      mergeable=$(gh api "repos/$repository/pulls/$number" --jq '.mergeable | tostring') || mergeable=null
      [ "$mergeable" != null ] && break
      sleep "${LOOK_AT_MERGEABLE_SECONDS:-4}"
    done
    if [ "$mergeable" != false ]; then git merge --abort; echo "#$number $branch: merges cleanly, left as it is"; outcome=level; return; fi
  else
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
  build=$(build_now)
  git show ":$stage:$manifest" | stamp "$build" > "$manifest"
  space_changelog
  git add "$manifest" "$changelog"
  git commit --quiet -m "Merge main into $branch, build $build"
  if ! git push --quiet origin "$branch"; then
    echo "::warning::#$number $branch: the push was refused, the branch moved meanwhile; left for its run"; outcome=left; return
  fi
  title=$(gh api "repos/$repository/pulls/$number" --jq .title | sed -E "s/\(build 1\.[0-9.]+\)/(build $build)/")
  gh api -X PATCH "repos/$repository/pulls/$number" -f title="$title" --silent
  gh api -X POST "repos/$repository/actions/workflows/build-and-test.yml/dispatches" -f ref="$branch"
  # After the build and test, which the test deploy waits on and finds by its commit.
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref="$branch"
  echo "#$number $branch: leveled with main, build $build, build and test and test deploy started"
  outcome=leveled
}

# Read whole before it runs, since checking out a branch replaces this file.
main() {
  repository="$1"
  scratch=$(mktemp)
  local one_pull="${2:-}" named="${3:-}" pulls reason failed age number branch commit group joined_state joined_branch joined_commit joined_base joined_count
  git fetch --quiet origin

  if [ -n "$one_pull" ]; then
    pulls=$(gh api "repos/$repository/pulls/$((10#$one_pull))" \
      --jq "select(.state == \"open\" and .base.ref == \"main\" and .head.repo.full_name == \"$repository\") | \"\(.number) \(.head.ref)\"")
    [ -z "$pulls" ] && { echo "#$one_pull: not an open pull request of this repository"; return; }
    level ${pulls}
    return
  fi

  pulls=$(gh api "repos/$repository/pulls?state=open&base=main&per_page=100" \
    --jq "[.[] | select(.draft == false and .auto_merge != null and .head.repo.full_name == \"$repository\")] | sort_by(.number)[] | \"\(.number) \(.head.ref) \(.head.sha)\"")
  if [ -z "$pulls" ]; then echo "Nobody is set to merge itself"; return; fi
  reason=$(main_not_ready)
  if [ -n "$reason" ]; then echo "Nobody moves up: $reason"; return; fi

  look_at_joined
  if [ "$joined_state" = tried ]; then land_joined; return; fi
  if [ "$joined_state" = going ]; then return; fi

  while read -r number branch commit <&3; do
    if [ -n "$named" ] && ! grep -qw "$number" <<< "$named"; then continue; fi
    failed=$(failed_checks "$commit")
    if [ -n "$failed" ]; then echo "::warning::#$number $branch: stepped over, failed $failed"; continue; fi
    # A change already level with main is on its way by itself and is left to finish.
    if ! git merge-base --is-ancestor origin/main "$commit"; then
      choose_group "$number $branch $commit" "$named"
      if [ "${#group[@]}" -ge 2 ]; then
        join_group
        [ "$joined_count" -ge 2 ] && return
      fi
    fi
    level "$number" "$branch"
    [ "$outcome" = leveled ] && return
    if [ "$outcome" = level ]; then
      age=$(( $(date +%s) - $(git log -1 --format=%ct "origin/$branch") ))
      if [ "$age" -lt "$on_its_way_seconds" ]; then echo "#$number $branch: on its way, so the rest wait"; return; fi
      echo "::warning::#$number $branch: passed over, not merged after $((age / 60)) minutes"
    fi
  done 3<<< "$pulls"
}

main "$@"; exit
