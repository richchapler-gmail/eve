#!/usr/bin/env bash
# Plays level-branches.sh on a small repository of its own against a stand-in for GitHub's answers, so each rule of the line to go live is tried
# before a push rather than on main. Usage: check-level-branches.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"
export GIT_CONFIG_GLOBAL="$work/gitconfig" GIT_CONFIG_SYSTEM=/dev/null
git config --global user.name check
git config --global user.email check@example.com
git config --global init.defaultBranch main

# The stand-in gh answers a question from one file, run through the caller's own --jq, and writes down what it is asked to change.
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
if [ "$2" = -X ]; then echo "$*" >> "$ANSWERS/changed"; exit 0; fi
case "$2" in
  */deploy-eve.yml/*) file=deploy ;;
  */check-runs*) file=checks.$(basename "$(dirname "$2")") ;;
  */status) file=status.$(basename "$(dirname "$2")") ;;
  */pulls\?*) file=pulls ;;
  */pulls/*) file=pull.$(basename "$2") ;;
esac
if [ ! -e "$ANSWERS/$file.json" ]; then
  case "$file" in checks.*) jq -r "$4" <<< '{"check_runs":[]}'; exit ;; status.*) jq -r "$4" <<< '{"statuses":[]}'; exit ;; *) exit 1 ;; esac
fi
jq -r "$4" "$ANSWERS/$file.json"
GH
chmod +x "$work/bin/gh"

manifest=eve-interface/Package.appxmanifest
changelog=eve-documentation/CHANGELOG.md
in_seed() { git -C "$work/seed" "$@"; }
# commit <branch> <build> <file> <its words> <minutes ago>: one change as a worker pushes it, with its build number and its changelog entry.
commit() {
  in_seed checkout --quiet "$1" 2>/dev/null || in_seed checkout --quiet -b "$1" "$start"
  echo "<Identity Version=\"1.2026.1224.$2\" />" > "$work/seed/$manifest"
  { echo "# Changelog"; echo; echo "### $1"; echo; tail -n +3 "$work/seed/$changelog"; } > "$work/entry"; cp "$work/entry" "$work/seed/$changelog"
  echo "$4" > "$work/seed/$3"
  in_seed add -A
  GIT_COMMITTER_DATE="$(date -d "${5:-90} minutes ago" -R)" in_seed commit --quiet -m "$1"
  in_seed push --quiet origin "$1"
}
tip() { git -C "$work/origin" rev-parse "$1"; }
# pull <number> <branch>: one set to merge itself, in conflict with main as every branch is after a merge.
pull() {
  jq -n --argjson number "$1" --arg ref "$2" --arg sha "$(tip "$2")" \
    '{number: $number, state: "open", draft: false, auto_merge: {}, base: {ref: "main"}, title: "A change (build 1.2026.1224.1)", mergeable: false, head: {ref: $ref, sha: $sha, repo: {full_name: "owner/repository"}}}' > "$work/answers/pull.$1.json"
  jq -s . "$work/answers"/pull.*.json > "$work/answers/pulls.json"
}
deploy() { jq -n --arg status "$1" --arg conclusion "$2" --arg sha "$3" '{workflow_runs: [{status: $status, conclusion: $conclusion, head_sha: $sha}]}' > "$work/answers/deploy.json"; }
failed_check() { echo "{\"check_runs\":[{\"name\":\"$2\",\"conclusion\":\"failure\"}]}" > "$work/answers/checks.$(tip "$1").json"; }

# main live at build 3, and two finished branches cut before it, so each conflicts with main on its build number alone.
answers() {
  rm -rf "$work/answers" "$work/origin" "$work/seed" "$work/clone"; mkdir "$work/answers"
  git init --quiet --bare "$work/origin"
  git clone --quiet "$work/origin" "$work/seed" 2>/dev/null
  mkdir -p "$work/seed/eve-interface" "$work/seed/eve-documentation" "$work/seed/tools"
  echo "$changelog merge=union" > "$work/seed/.gitattributes"
  cp "$tools/level-branches.sh" "$work/seed/tools/"
  echo '<Identity Version="1.2026.1224.0" />' > "$work/seed/$manifest"
  printf '# Changelog\n\n### first\n\nWords.\n' > "$work/seed/$changelog"
  in_seed checkout --quiet -B main; in_seed add -A; in_seed commit --quiet -m first; in_seed push --quiet origin main
  start=$(in_seed rev-parse HEAD)
  commit first-branch 1 first.txt one
  commit second-branch 2 second.txt two
  commit main 3 main.txt three
  pull 7 first-branch; pull 12 second-branch
  deploy completed success "$(tip main)"
}
failures=0
# check <what it covers> <words the script must say> <the branches it levels, or nothing> [one pull request's number]
check() {
  local said leveled="" branch
  rm -rf "$work/clone"; git clone --quiet "$work/origin" "$work/clone"
  git -C "$work/origin" for-each-ref --format='%(refname:short) %(objectname)' refs/heads > "$work/before"
  said=$(cd "$work/clone" && ANSWERS="$work/answers" PATH="$work/bin:$PATH" LOOK_AT_MERGEABLE_SECONDS=0 bash tools/level-branches.sh owner/repository "${4:-}" 2>&1) || said="$said (failed)"
  while read -r branch commit; do [ "$(tip "$branch")" = "$commit" ] || leveled="$leveled${leveled:+ }$branch"; done < "$work/before"
  if [[ "$said" == *"$2"* && "$said" != *"(failed)" && "$leveled" == "$3" ]]; then echo "passed: $1"; else echo "FAILED: $1: leveled \"$leveled\", said: $said"; failures=$((failures + 1)); fi
}

answers; check "the lowest number alone moves up" "#7 first-branch: leveled with main" first-branch
git -C "$work/origin" show "first-branch:$manifest" | grep -q 'Version="1.2026.1224.[0-3]"' && { echo "FAILED: the build was not restamped"; failures=$((failures + 1)); }
[ "$(git -C "$work/origin" show "first-branch:$changelog" | grep -c '^### ')" = 3 ] || { echo "FAILED: a changelog entry was lost"; failures=$((failures + 1)); }
[ "$(grep -o '[a-z-]*.yml/dispatches' "$work/answers/changed" | paste -sd' ')" = "build-and-test.yml/dispatches deploy-eve.yml/dispatches" ] || { echo "FAILED: its build and its try were not both started"; failures=$((failures + 1)); }
pull 7 first-branch; check "the next waits while one is on its way" "on its way, so the rest wait" ""
failed_check first-branch build-and-test; check "one that failed once leveled steps out and the next moves up" "#12 second-branch: leveled" second-branch
answers; deploy in_progress "" "$(tip main)"; check "nobody moves up while main deploys" "main is still deploying" ""
answers; deploy completed failure "$(tip main)"; check "nobody moves up after a failed deploy" "ended failure" ""
check "one named by number moves up all the same, to fix main" "#12 second-branch: leveled" second-branch 12
answers; deploy completed success "$start"; check "nobody moves up before main's deploy has started" "has not started yet" ""
answers; live=$(tip main); in_seed checkout --quiet main; echo more > "$work/seed/README.md"; in_seed add -A; in_seed commit --quiet -m notes; in_seed push --quiet origin main
deploy completed success "$live"; check "a merge of notes alone, which deploys nothing, holds nobody" "#7 first-branch: leveled" first-branch
answers; rm "$work/answers/deploy.json"; check "a deploy GitHub does not answer about is never read as done" "could not be read" ""
answers; failed_check first-branch deploy-evetest; check "one that failed its try is stepped over" "failed deploy-evetest" second-branch
answers; echo '{"statuses":[{"context":"tried-on-test","state":"failure"}]}' > "$work/answers/status.$(tip first-branch).json"; check "one marked failed on the test copy is stepped over" "failed tried-on-test" second-branch
answers; failed_check first-branch level-branches; check "this workflow's own failure holds no change back" "#7 first-branch: leveled" first-branch
answers; commit first-branch 1 main.txt other; pull 7 first-branch; check "one in conflict beyond its build number is left for its run" "conflicts beyond the version" second-branch
answers; in_seed checkout --quiet first-branch; in_seed merge --quiet -X ours -m level main > /dev/null 2>&1; GIT_COMMITTER_DATE="$(date -d '50 minutes ago' -R)" in_seed commit --quiet --amend --no-edit; in_seed push --quiet origin first-branch
pull 7 first-branch; check "one that never finishes is passed over after 45 minutes" "passed over, not merged after 50 minutes" second-branch
answers; echo '[]' > "$work/answers/pulls.json"; check "nobody set to merge itself levels nobody" "Nobody is set" ""

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
