#!/usr/bin/env bash
# Joins finished changes into one, so they are tried on the test copy and go live once instead of each in turn. Read by level-branches.sh, never run alone.
# A joined branch is main and one commit a change, so what was tried is moved to main whole; one that fails is split until the failing change is alone.
# decision-finished-changes-are-tried-and-go-live-together

# More than this and a failure costs more tries to split than the joining saved.
largest_group=5

# The version every change stamps, blanked, so two manifests can be compared for anything else.
without_version() { sed -E 's/Version="1\.[0-9.]+"( \/>)/Version=""\1/'; }

# version.year.monthday.hhmm in Central, no part starting with a zero: platform-a-package-version-part-has-no-leading-zero
build_now() {
  local year monthday minute
  read -r year monthday minute <<< "$(TZ=America/Chicago date '+%Y %m%d %H%M')"
  echo "1.$year.$((10#$monthday)).$((10#$minute))"
}
# stamp <build>: the manifest on its input with that build.
stamp() { sed -E "s/Version=\"1\.[0-9.]+\"( \/>)/Version=\"$1\"\1/"; }
# The changelog's union join keeps both entries but not the blank line between them.
space_changelog() {
  awk 'NR > 1 && /^### / && previous != "" { print "" } { print; previous = $0 }' "$changelog" > "$scratch" && cp "$scratch" "$changelog"
}

# Whether a check has passed on a commit, as its own check or as the status a run started by hand posts.
has_passed() {
  local passes
  passes=$({
    gh api "repos/$repository/commits/$1/check-runs?per_page=100" --jq ".check_runs[] | select(.name == \"$2\" and .conclusion == \"success\") | .name"
    gh api "repos/$repository/commits/$1/status" --jq ".statuses[] | select(.context == \"$2\" and .state == \"success\") | .context"
  }) || return 1
  [ -n "$passes" ]
}

# The files a change touches that could meet another's; every change touches the build number and the changelog, and tests that merge cleanly do not meet.
own_files() { git diff --name-only "origin/main...$1" | grep -vxF -e "$manifest" -e "$changelog" | grep -v '^eve-tests/' || true; }

# Why a change is tried and goes live by itself, or nothing when it may be joined.
goes_alone() {
  local number="$1" commit="$2" files columns opens
  opens=$(gh api "repos/$repository/pulls/$number" --jq '(.body // "") | ltrimstr("\ufeff") | .[0:200]') || { echo "its description could not be read"; return; }
  if grep -q '⚠️' <<< "$opens"; then echo "a big change"; return; fi
  files=$(git diff --name-only "origin/main...$commit") || { echo "its files could not be read"; return; }
  if grep -qE '^\.github/|^eve-service/|^tools/(join|level|mark|wait)-|[Hh]earth' <<< "$files"; then echo "Hearth, the service or the line itself"; return; fi
  if grep -E '^eve-interface/Deploy/' <<< "$files" | grep -v '/azure-api-management-schema-' \
    | grep -qE 'deploy-manifest\.json|OAuth|Access|Role|Identity|ApiManagement|api-management|EveUsers|Registration'; then echo "sign-in or permissions"; return; fi
  columns=$(git diff "origin/main...$commit" -- 'eve-interface/Deploy/*.kql' 'eve-interface/Deploy/*Schema*.cs' eve-interface/Deploy/DataExplorerTables.cs \
    | grep -E '^[+-][^+-]' | grep -E '\.(create|alter|drop|rename)[a-z-]* (table|column)|: ?(string|long|int|real|bool|datetime|timespan|dynamic|guid)\b') || true
  if [ -n "$columns" ]; then echo "a table's columns"; fi
}

# The joined branches of the last day that are not on main, newest first, as "branch commit parent-on-main".
joined_branches() {
  local branch commit main_tip
  main_tip=$(git rev-parse origin/main)
  git for-each-ref --sort=-committerdate --format='%(refname:lstrip=3) %(objectname) %(committerdate:unix)' 'refs/remotes/origin/20*-joined' \
    | awk -v oldest="$(( $(date +%s) - 86400 ))" '$3 > oldest { print $1, $2 }' \
    | while read -r branch commit; do
        git merge-base --is-ancestor "$commit" "$main_tip" || echo "$branch $commit $(git merge-base "$commit" "$main_tip")"
      done
}
# Whether main refused a joined branch in the last day, when joining more would only waste their tries.
main_refuses() {
  local branch commit base
  while read -r branch commit base <&4; do
    if [ -n "$commit" ] && grep -q 'moved-to-main' <<< "$(failed_checks "$commit")"; then return 0; fi
  done 4<<< "$(joined_branches)"
  return 1
}
# The changes a joined branch holds, as "number commit", in the order they were joined.
members_of() { git log --reverse --format='%(trailers:key=Joined-change,valueonly)' "$2..$1" | grep -E '^[0-9]+ [0-9a-f]{40}$' || true; }

# What the newest joined branch cut from main as it stands is doing: joined_state is tried, going, or nothing when the line moves on without it.
look_at_joined() {
  local branch commit base number member age
  joined_state=""
  while read -r branch commit base <&4; do
    [ "$base" = "$(git rev-parse origin/main)" ] || continue
    if [ -n "$(failed_checks "$commit")" ]; then return; fi
    # One pushed to again, closed or no longer set to merge itself takes the whole group back to the line.
    while read -r number member; do
      if ! grep -qE "^$number [^ ]+ $member$" <<< "$pulls"; then echo "$branch: #$number has changed since it was joined, so the group is let go"; return; fi
    done <<< "$(members_of "$commit" "$base")"
    joined_branch="$branch"; joined_commit="$commit"; joined_base="$base"
    if has_passed "$commit" build-and-test && has_passed "$commit" tried-on-test; then joined_state=tried; return; fi
    age=$(( $(date +%s) - $(git log -1 --format=%ct "$commit") ))
    if [ "$age" -lt "$on_its_way_seconds" ]; then joined_state=going; echo "$branch: on its way, so the rest wait"; else echo "::warning::$branch: not tried after $((age / 60)) minutes, so its changes are split"; fi
    return
  done 4<<< "$(joined_branches)"
}

# Moves main to the joined commit, the very one that was tried, starts main's build and deploy, which a push by this workflow's token does not, and closes
# each change's own pull request, which main now holds.
land_joined() {
  local number member
  if ! git push --quiet origin "$joined_commit:refs/heads/main"; then
    git fetch --quiet origin
    if [ "$(git rev-parse origin/main)" != "$joined_base" ]; then echo "$joined_branch: main moved first, so its changes are joined again"; return; fi
    gh api -X POST "repos/$repository/statuses/$joined_commit" -f state=failure -f context=moved-to-main -f description="passed, and main refused it" --silent
    echo "::error::$joined_branch: passed, and main refused it, so changes go one at a time for a day"; return 1
  fi
  gh api -X POST "repos/$repository/actions/workflows/build-and-test.yml/dispatches" -f ref=main
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref=main
  while read -r number member; do
    gh api -X POST "repos/$repository/issues/$number/comments" -f body="Merged: tried on the test copy together with others and moved to main with them, as $joined_branch ($joined_commit)." --silent
    gh api -X PATCH "repos/$repository/pulls/$number" -f state=closed --silent
    echo "#$number: live with $joined_branch"
  done <<< "$(members_of "$joined_commit" "$joined_base")"
}

# Cuts a group already known to fail, or never finished, to its first half, until no such group is inside it; the array group holds "number branch commit".
split_known_failures() {
  local branch commit base number member members size again=yes line
  while [ "$again" = yes ]; do
    again=no
    while read -r branch commit base <&4; do
      [ -z "$branch" ] && continue
      members=$(members_of "$commit" "$base")
      size=$(grep -c . <<< "$members") || continue
      while read -r number member; do
        printf '%s\n' "${group[@]}" | grep -qE "^$number [^ ]+ $member$" || continue 2
      done <<< "$members"
      [ -n "$(failed_checks "$commit")" ] || { [ "$base" = "$(git rev-parse origin/main)" ] \
        && [ $(( $(date +%s) - $(git log -1 --format=%ct "$commit") )) -ge "$on_its_way_seconds" ]; } || continue
      echo "$branch failed with $(cut -d ' ' -f 1 <<< "$members" | sed 's/^/#/' | paste -sd, - | sed 's/,/, /g'), so half of them are tried"
      line=$(printf '%s\n' "${group[@]}")
      mapfile -t group < <(head -n $(( (size + 1) / 2 )) <<< "$members" | while read -r number member; do grep -E "^$number [^ ]+ $member$" <<< "$line"; done)
      again=yes; break
    done 4<<< "$(joined_branches)"
  done
}

# choose_group <the front's line> <the changes named to go together, or nothing>: the front and up to four finished ones behind it that keep apart.
choose_group() {
  local front="$1" named="$2" number branch commit reason taken files
  read -r number branch commit <<< "$front"
  group=("$front")
  has_passed "$commit" build-and-test || return 0
  if main_refuses; then echo "Nothing is joined: main refused the last joined branch"; return; fi
  reason=$(goes_alone "$number" "$commit")
  if [ -n "$reason" ]; then echo "#$number $branch: goes alone, $reason"; return; fi
  taken=$(own_files "$commit")
  while read -r number branch commit <&5; do
    [ "${#group[@]}" -lt "$largest_group" ] || break
    [ "$number" -gt "${front%% *}" ] || continue
    if [ -n "$named" ] && ! grep -qw "$number" <<< "$named"; then continue; fi
    has_passed "$commit" build-and-test && [ -z "$(failed_checks "$commit")" ] || continue
    reason=$(goes_alone "$number" "$commit")
    if [ -n "$reason" ]; then echo "#$number $branch: not joined, $reason"; continue; fi
    files=$(own_files "$commit")
    # Changes a person or the Testing Manager named together may meet in a file, so long as they merge.
    if [ -z "$named" ] && [ -n "$files" ] && grep -qxFf <(echo "$files") <<< "$taken"; then echo "#$number $branch: not joined, it changes a file another one does"; continue; fi
    group+=("$number $branch $commit"); taken=$(printf '%s\n%s' "$taken" "$files")
  done 5<<< "$pulls"
  split_known_failures
}

# Builds the joined branch from the array group and starts its build and its try. joined_count is how many went in; under two nothing is pushed.
join_group() {
  local build name line number branch commit title about conflicts
  build=$(build_now); name="$(TZ=America/Chicago date +%Y%m%d%H%M)-joined"; joined_count=0
  git checkout --quiet --detach origin/main
  for line in "${group[@]}"; do
    read -r number branch commit <<< "$line"
    git merge --squash --quiet "$commit" > /dev/null 2>&1 || true
    conflicts=$(git diff --name-only --diff-filter=U | grep -vxF "$manifest") || conflicts=""
    if [ -n "$conflicts" ] || ! cmp --silent <(git show "HEAD:$manifest" | without_version) <(git show "$commit:$manifest" | without_version); then
      git reset --quiet --hard
      echo "#$number $branch: not joined, it conflicts in $(echo ${conflicts:-the manifest} | tr '\n' ' ')"; continue
    fi
    # The last commit alone moves the build number, so What's New shows the group as one build with a line for each change.
    git checkout --quiet HEAD -- "$manifest"
    space_changelog; git add "$changelog"
    if git diff --cached --quiet; then echo "#$number $branch: not joined, main already holds it"; continue; fi
    title=$(gh api "repos/$repository/pulls/$number" --jq .title | sed -E "s/ *\(build 1\.[0-9.]+\)//")
    # What the change says it is about goes with it, since the panel by the clock draws its icon from the merged message.
    about=$(git log --format=%B "origin/main..$commit" | sed -n 's/^[[:space:]]*\(About: [A-Za-z]*\)[[:space:]]*$/\1/p' | head -1 || true)
    [ -z "$about" ] || about="$about"$'\n\n'
    printf '%s (build %s) (#%s)\n\n%sJoined-change: %s %s\n' "$title" "$build" "$number" "$about" "$number" "$commit" > "$scratch"
    git commit --quiet -F "$scratch"
    joined_count=$((joined_count + 1))
  done
  [ "$joined_count" -ge 2 ] || return 0
  git show "HEAD:$manifest" | stamp "$build" > "$manifest"
  git add "$manifest"
  git commit --quiet --amend --no-edit
  git push --quiet origin "HEAD:refs/heads/$name"
  gh api -X POST "repos/$repository/actions/workflows/build-and-test.yml/dispatches" -f ref="$name"
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref="$name"
  echo "$name: $joined_count changes joined, build $build, build and test and test deploy started"
}
