#!/usr/bin/env bash
# Joins finished changes into one, so they are tried on the test copy once, together, and go live as one. Read by level-branches.sh, never run alone.
# A joined branch is main and one commit a change, so what was tried is moved to main whole; one that fails is split until the failing change is alone,
# and that one goes back to its worker. One change with nobody to join is a joined branch of one, so every change takes the same way.
# decision-finished-changes-are-tried-and-go-live-together

# More than this and a failure costs more tries to split than the joining saved.
largest_group=5
# Why one goes alone that is also tried with nothing on the other copies, since it may change what the copies share.
big_change="a big change"
sign_in_change="sign-in or permissions"
# Whether nothing else may be tried beside it: a big change, and one to sign-in or the gateway, which every copy shares with the live eve.
goes_with_nothing_beside() { [ "$1" = "$big_change" ] || [ "$1" = "$sign_in_change" ]; }

# The version every change stamps, blanked, so two manifests can be compared for anything else.
without_version() { sed -E 's/Version="1\.[0-9.]+"( \/>)/Version=""\1/'; }

this_minute() { TZ=America/Chicago date +%Y%m%d%H%M; }
# build_at <YYYYMMDDhhmm>: version.year.monthday.hhmm, no part starting with a zero: platform-a-package-version-part-has-no-leading-zero
build_at() { echo "1.${1:0:4}.$((10#${1:4:4})).$((10#${1:8:4}))"; }
# stamp <build>: the manifest on its input with that build.
stamp() { sed -E "s/Version=\"1\.[0-9.]+\"( \/>)/Version=\"$1\"\1/"; }
# join_changelog <onto> <change>: the changelog of the first with the entries the second adds, whole, since git's union can lose an entry's words. Run from
# a copy made at the start, since checking out a branch replaces this folder: decision-changelog-entries-are-joined-whole
join_changelog() { python3 "$changelog_joiner" "$1" "$2"; git add "$changelog"; }

# Whether a check has passed on a commit, as its own check or as the status a run started by hand posts.
has_passed() {
  local passes
  passes=$({
    gh api "repos/$repository/commits/$1/check-runs?per_page=100" --jq ".check_runs[] | select(.name == \"$2\" and .conclusion == \"success\") | .name"
    gh api "repos/$repository/commits/$1/status" --jq ".statuses[] | select(.context == \"$2\" and .state == \"success\") | .context"
  }) || return 1
  [ -n "$passes" ]
}

# Whether a check is still running on a commit. One that never started, as for a change of notes alone, is left to the joined branch's own build.
is_building() {
  local running
  running=$(gh api "repos/$repository/commits/$1/check-runs?per_page=100" \
    --jq '.check_runs[] | select((.name | IN("built", "build-and-test")) and (.status | IN("queued", "in_progress", "waiting", "pending"))) | .name') || return 0
  [ -n "$running" ]
}

# The copies of eve a change may be tried on, by name: the first, and each in main's own testCopies. One that cannot be read leaves the first alone.
# decision-finished-changes-take-whichever-copy-is-free
copies_of_eve() { { echo test; git show origin/main:appsettings.json 2>/dev/null | jq -r '.testCopies[]? | select(test("^test[0-9]{2}$"))' 2>/dev/null || true; } | awk '!seen[$0]++'; }

# What the next change is joined on, join_base, with the change merged into it, as a tree nobody checks out, so a change is read by what it would alter
# there: one built on another that has gone live since is not taken for that other one too. Left with its conflicts, which joining then settles.
merged_tree() {
  local tree
  tree=$(git merge-tree --write-tree --name-only --no-messages "$join_base" "$1") || [ $? = 1 ] || return 1
  echo "${tree%%$'\n'*}"
}
changed_files() { local tree; tree=$(merged_tree "$1") && git diff --name-only "$join_base" "$tree"; }

# A change to a workflow keeps its own branch, since GitHub lets no workflow push one merged into something new:
# platform-githubs-own-token-cannot-push-a-workflow-file-merged-into-something-new
changes_a_workflow() { grep -q '^\.github/workflows/' <<< "$(changed_files "$1")"; }

# Sends a change back to its worker: a failed mark on its newest commit, which keeps it out of the line until its worker pushes again.
send_back() {
  local number="$1" commit="$2" reason="$3" address="${4:-}"
  gh api -X POST "repos/$repository/statuses/$commit" -f state=failure -f context=back-to-its-worker -f description="${reason:0:140}" ${address:+-f target_url="$address"} --silent
  sent_back="$sent_back $commit"
  echo "::warning::#$number: back to its worker, $reason"
}

# Why a change is tried and goes live by itself, or nothing when it may be joined.
goes_alone() {
  local number="$1" commit="$2" files tree columns words
  words=$(gh api "repos/$repository/pulls/$number" --jq '(.body // "") | ltrimstr("\ufeff")') || { echo "its description could not be read"; return; }
  if grep -q '⚠️' <<< "${words:0:200}"; then echo "$big_change"; return; fi
  tree=$(merged_tree "$commit") && files=$(git diff --name-only "$join_base" "$tree") || { echo "its files could not be read"; return; }
  # Before the other reasons, since it alone also keeps the other copies clear.
  if grep -E '^eve-interface/Deploy/' <<< "$files" | grep -v '/azure-api-management-schema-' \
    | grep -qE 'deploy-manifest\.json|OAuth|Access|Role|Identity|ApiManagement|api-management|EveUsers|Registration'; then echo "$sign_in_change"; return; fi
  if grep -qi '^try alone' <<< "$words"; then echo "its worker asked"; return; fi
  if grep -qE '^\.github/|^tools/(join|level|mark|wait)-|[Hh]earth' <<< "$files"; then echo "Hearth or the line itself"; return; fi
  # It is built onto Hearth and the laptop, and the test copy cannot try it, so it neither waits for the others' try nor hides behind it.
  if ! grep -vxF "$manifest" <<< "$files" | grep -qvE '^(eve-service|eve-tests|eve-documentation)/|\.md$' && grep -q '^eve-service/' <<< "$files"; then echo "only the program on the owner's machines"; return; fi
  columns=$(git diff "$join_base" "$tree" -- 'eve-interface/Deploy/*.kql' 'eve-interface/Deploy/*Schema*.cs' eve-interface/Deploy/DataExplorerTables.cs \
    | grep -E '^[+-][^+-]' | grep -E '\.(create|alter|drop|rename)[a-z-]* (table|column)|: ?(string|long|int|real|bool|datetime|timespan|dynamic|guid)\b') || true
  if [ -n "$columns" ]; then echo "a table's columns"; fi
}

# The joined branches of the last day that are not on main, newest first, as "branch commit base". The base is main's commit it was made from, or the
# joined branch still on its way that it was put on top of, so what it holds beyond its base is its own changes.
joined_branches() {
  local branch commit main_tip listed other under base
  main_tip=$(git rev-parse origin/main)
  listed=$(git for-each-ref --sort=-committerdate --format='%(refname:lstrip=3) %(objectname) %(committerdate:unix)' 'refs/remotes/origin/20*-joined' \
    | awk -v oldest="$(( $(date +%s) - 86400 ))" '$3 > oldest { print $1, $2 }' \
    | while read -r branch commit; do git merge-base --is-ancestor "$commit" "$main_tip" || echo "$branch $commit"; done)
  while read -r branch commit; do
    [ -n "$branch" ] || continue
    base=$(git merge-base "$commit" "$main_tip")
    while read -r under other; do
      if [ "$other" != "$commit" ] && git merge-base --is-ancestor "$other" "$commit" && git merge-base --is-ancestor "$base" "$other"; then base="$other"; fi
    done <<< "$listed"
    echo "$branch $commit $base"
  done <<< "$listed"
}
# Whether main refused a joined branch in the last day, when joining more would only waste their tries.
main_refuses() {
  local branch commit base
  while read -r branch commit base <&4; do
    if [ -n "$commit" ] && grep -q 'main-refused' <<< "$(failed_checks "$commit")"; then return 0; fi
  done 4<<< "$(joined_branches)"
  return 1
}
# The changes a joined branch holds, as "number commit", in the order they were joined.
members_of() { git log --reverse --format='%(trailers:key=Joined-change,valueonly)' "$2..$1" | grep -E '^[0-9]+ [0-9a-f]{40}$' || true; }

# What the joined branches on their way are doing, from the one next to go live up: each is made on the one before it, so when that one goes live the next
# is still exactly what was tried. joined_state is the first one's, tried, going, or nothing when the line moves on without it. join_base is what the next
# is joined on, on_their_way how many are still being tried, going the lines of those, stacked how many there are, and in_line the changes they hold.
# held says why nothing is put on top. Only the first is judged: one above it may have failed for what is beneath it, so it waits to be the first itself.
look_at_joined() {
  local branch commit base number member age members failed line listed
  joined_state=""; join_base=$(git rev-parse origin/main); on_their_way=0; stacked=0; going=""; in_line=""; held=""
  listed=$(joined_branches)
  while line=$(awk -v base="$join_base" '$3 == base { print; exit }' <<< "$listed") && [ -n "$line" ]; do
    read -r branch commit base <<< "$line"
    members=$(members_of "$commit" "$base")
    failed=$(failed_checks "$commit")
    if [ -n "$failed" ]; then
      if [ "$stacked" -gt 0 ]; then held="$branch failed, and is judged once what is beneath it is live"; return; fi
      # Alone and failed, so it is the one that broke; two or more are split by choose_group.
      if [ "$(grep -c . <<< "$members")" = 1 ]; then send_back $members "tried alone on main as it is, failed $failed" "https://github.com/$repository/commit/$commit"; fi
      return
    fi
    # One pushed to again, closed or no longer set to merge itself takes the whole group back to the line.
    while read -r number member; do
      if ! grep -qE "^$number [^ ]+ $member$" <<< "$pulls"; then echo "$branch: #$number has changed since it was joined, so the group is let go"; return; fi
    done <<< "$members"
    if has_passed "$commit" build-and-test && has_passed "$commit" tried-on-test; then
      if [ "$stacked" = 0 ]; then joined_state=tried; fi
    else
      age=$(( $(date +%s) - $(git log -1 --format=%ct "$commit") ))
      if [ "$age" -ge "$on_its_way_seconds" ]; then
        if [ "$stacked" -gt 0 ]; then held="$branch is not tried after $((age / 60)) minutes"
        elif [ "$(grep -c . <<< "$members")" = 1 ]; then send_back $members "its try never finished, $((age / 60)) minutes" "https://github.com/$repository/commit/$commit"
        else echo "::warning::$branch: not tried after $((age / 60)) minutes, so its changes are split"; fi
        return
      fi
      if [ "$stacked" = 0 ]; then joined_state=going; fi
      on_their_way=$((on_their_way + 1)); going="$going$branch $commit"$'\n'
    fi
    if [ "$stacked" = 0 ]; then joined_branch="$branch"; joined_commit="$commit"; joined_base="$base"; fi
    stacked=$((stacked + 1)); join_base="$commit"; in_line="$in_line$members"$'\n'
    if git log --format='%(trailers:key=Nothing-beside,valueonly)' "$base..$commit" | grep -q .; then held="$branch is tried with nothing beside it"; return; fi
  done
}

# Main's rule can read a check as pending for seconds after the check itself reads as passed, so main is asked again before that counts as a refusal.
push_to_main() {
  local said asked=0
  while ! said=$(git push --quiet origin "$joined_commit:refs/heads/main" 2>&1); do
    [ -z "$said" ] || echo "$said"
    asked=$((asked + 1))
    if [ "$asked" -ge 6 ] || ! grep -qE '(is|are) (pending|expected)' <<< "$said"; then return 1; fi
    echo "$joined_branch: main has not seen that it passed, asked $asked times"
    sleep "${LOOK_AT_RULE_SECONDS:-15}"
  done
}

# Moves main to the joined commit, the very one that was tried, starts main's build and deploy, which a push by this workflow's token does not, and closes
# each change's own pull request, which main now holds.
land_joined() {
  local number member
  if ! push_to_main; then
    git fetch --quiet origin
    if [ "$(git rev-parse origin/main)" != "$joined_base" ]; then echo "$joined_branch: main moved first, so its changes are joined again"; return; fi
    gh api -X POST "repos/$repository/statuses/$joined_commit" -f state=failure -f context=main-refused -f description="passed, and main refused it" --silent
    echo "::error::$joined_branch: passed, and main refused it, so changes go one at a time for a day"; return 1
  fi
  start_main "$joined_commit"
  while read -r number member; do
    gh api -X POST "repos/$repository/issues/$number/comments" -f body="Merged: tried on the test copy as $joined_branch, with whatever was finished beside it, and moved to main as it was tried ($joined_commit)." --silent
    gh api -X PATCH "repos/$repository/pulls/$number" -f state=closed --silent
    echo "#$number: live with $joined_branch"
  done <<< "$(members_of "$joined_commit" "$joined_base")"
}

# Cuts a group already known to fail, or never finished, to its first half, until no such group is inside it; the array group holds "number branch commit".
# One that failed on top of a joined branch that never went live says nothing about its own changes.
split_known_failures() {
  local branch commit base number member members size again=yes line
  while [ "$again" = yes ]; do
    again=no
    while read -r branch commit base <&4; do
      [ -z "$branch" ] && continue
      if [ "$base" != "$join_base" ] && ! git merge-base --is-ancestor "$base" origin/main; then continue; fi
      members=$(members_of "$commit" "$base")
      size=$(grep -c . <<< "$members") || continue
      [ "$size" -ge 2 ] || continue
      while read -r number member; do
        printf '%s\n' "${group[@]}" | grep -qE "^$number [^ ]+ $member$" || continue 2
      done <<< "$members"
      [ -n "$(failed_checks "$commit")" ] || { [ "$base" = "$join_base" ] \
        && [ $(( $(date +%s) - $(git log -1 --format=%ct "$commit") )) -ge "$on_its_way_seconds" ]; } || continue
      echo "$branch failed with $(cut -d ' ' -f 1 <<< "$members" | sed 's/^/#/' | paste -sd, - | sed 's/,/, /g'), so half of them are tried"
      line=$(printf '%s\n' "${group[@]}")
      mapfile -t group < <(head -n $(( (size + 1) / 2 )) <<< "$members" | while read -r number member; do grep -E "^$number [^ ]+ $member$" <<< "$line"; done)
      again=yes; break
    done 4<<< "$(joined_branches)"
  done
}

# choose_group <the front's line> <the changes named to go together, or nothing>: the front and up to four finished ones behind it. None needs a
# try of its own first, and two that change one file go together whenever they merge, since what is tried is the two of them joined.
choose_group() {
  local front="$1" named="$2" number branch commit reason behind=""
  read -r number branch commit <<< "$front"
  group=("$front"); alone=""
  reason=$(goes_alone "$number" "$commit")
  if [ -n "$reason" ]; then alone="$reason"; echo "#$number $branch: goes alone, $reason"; return; fi
  while read -r number branch commit <&5; do
    [ "${#group[@]}" -lt "$largest_group" ] || break
    if [ -z "$behind" ]; then [ "$number" = "${front%% *}" ] && behind=yes; continue; fi
    if [ -n "$named" ] && ! grep -qw "$number" <<< "$named"; then continue; fi
    [ -z "$(failed_checks "$commit")" ] || continue
    if is_building "$commit"; then echo "#$number $branch: not joined, its build has not finished"; continue; fi
    if changes_a_workflow "$commit"; then echo "#$number $branch: not joined, it changes a workflow"; continue; fi
    reason=$(goes_alone "$number" "$commit")
    if [ -n "$reason" ]; then echo "#$number $branch: not joined, $reason"; continue; fi
    group+=("$number $branch $commit")
  done 5<<< "$pulls"
  split_known_failures
}

# Builds the joined branch from the array group, on join_base, and starts its build and its try. joined_count is how many went in; with none nothing is pushed.
join_group() {
  local minute build name line number branch commit title sentence about conflicts words
  joined_count=0
  # Two started in one look are a minute apart, since each is a build of its own and named for its minute.
  while minute=$(this_minute); name="$minute-joined"; git rev-parse --quiet --verify "refs/remotes/origin/$name" > /dev/null; do sleep "${LOOK_AT_MINUTE_SECONDS:-5}"; done
  build=$(build_at "$minute")
  git checkout --quiet --detach "$join_base"
  for line in "${group[@]}"; do
    read -r number branch commit <<< "$line"
    git merge --squash --quiet "$commit" > /dev/null 2>&1 || true
    conflicts=$(git diff --name-only --diff-filter=U | grep -vxF "$manifest") || conflicts=""
    if [ -n "$conflicts" ] || ! cmp --silent <(git show "HEAD:$manifest" | without_version) <(git show "$commit:$manifest" | without_version); then
      git reset --quiet --hard
      words="it conflicts in $(echo ${conflicts:-the manifest} | tr '\n' ' ')"
      # In conflict with main itself, it waits on its worker; with one joined before it or still on its way, on nothing but its turn.
      if [ "$joined_count" = 0 ] && [ "$stacked" = 0 ]; then send_back "$number" "$commit" "$words"; else echo "#$number $branch: not joined, $words"; fi
      continue
    fi
    # The last commit alone moves the build number, so What's New shows the group as one build with a line for each change.
    git checkout --quiet HEAD -- "$manifest"
    join_changelog HEAD "$commit"
    if git diff --cached --quiet; then
      if [ "$stacked" = 0 ]; then send_back "$number" "$commit" "main already holds it"; else echo "#$number $branch: not joined, one on its way already holds it"; fi
      continue
    fi
    title=$(gh api "repos/$repository/pulls/$number" --jq .title | sed -E "s/ *\(build 1\.[0-9.]+\)//")
    # What the change does for the person, its description's first line, goes beneath the title, and with it what it is about and who made it, since
    # What's New is read from the merged message alone. A mark that would keep main from deploying never goes with it.
    sentence=$(gh api "repos/$repository/pulls/$number" --jq '(.body // "") | ltrimstr("\ufeff")' | tr -d '\r' | grep -vEi '^[[:space:]]*($|⚠️|go first|try alone)|\[(skip|no) ci\]|\[ci skip\]' | head -1 || true)
    [ -z "$sentence" ] || sentence="$sentence"$'\n\n'
    about=$(git log --format=%B "$join_base..$commit" | sed -nE "s/^[[:space:]]*((About|By): [A-Za-z0-9' ]*[A-Za-z0-9])[[:space:]]*\$/\\1/p" | awk -F: '!seen[$1]++' || true)
    [ -z "$about" ] || about="$about"$'\n\n'
    printf '%s (build %s) (#%s)\n\n%s%sJoined-change: %s %s\n' "$title" "$build" "$number" "$sentence" "$about" "$number" "$commit" > "$scratch"
    if goes_with_nothing_beside "$alone"; then echo "Nothing-beside: $alone" >> "$scratch"; fi
    git commit --quiet -F "$scratch"
    joined_count=$((joined_count + 1))
  done
  [ "$joined_count" -ge 1 ] || return 0
  git show "HEAD:$manifest" | stamp "$build" > "$manifest"
  git add "$manifest"
  git commit --quiet --amend --no-edit
  git push --quiet origin "HEAD:refs/heads/$name"
  gh api -X POST "repos/$repository/actions/workflows/build-and-test.yml/dispatches" -f ref="$name"
  gh api -X POST "repos/$repository/actions/workflows/deploy-eve.yml/dispatches" -f ref="$name"
  echo "$name: $joined_count change$([ "$joined_count" = 1 ] || echo s) joined, build $build, build and test and test deploy started"
}
