#!/usr/bin/env bash
# Plays put-approved-live.sh against a stand-in for GitHub, since what it puts in line goes live with nobody asked again. Usage: check-put-approved-live.sh
set -euo pipefail
tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
export ASKED="$work/asked"; touch "$ASKED"; mkdir "$work/bin"
# Each pull request is one case by its number; its build ended at 10:00 but for 4, built after the owner was asked, and 5, not passed.
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
echo "$*" >> "$ASKED"
case "$*" in
  *graphql*id=node7*) exit 1 ;;
  *graphql*|*dispatches*) ;;
  */pulls/2\ *) echo "open true false main o/r c2 node2" ;;
  */pulls/3\ *) echo "open false true main o/r c3 node3" ;;
  */pulls/6\ *) echo "open false false main stranger/r c6 node6" ;;
  */pulls/8\ *) echo "closed false false main o/r c8 node8" ;;
  */pulls/9\ *) echo "open false false other o/r c9 node9" ;;
  */pulls/*) n=${2##*/}; echo "open false false main o/r c$n node$n" ;;
  */commits/c4/*) echo 2026-12-25T12:00:00Z ;;
  */commits/c5/*) echo "" ;;
  */commits/*) echo 2026-12-25T10:00:00Z ;;
esac
GH
chmod +x "$work/bin/gh"
run() { : > "$ASKED"; printf '%s\n' "$@" > "$work/list"; PATH="$work/bin:$PATH" bash "$tools/put-approved-live.sh" o/r "$work/list" "$work/told" > "$work/said"; }
line() { echo "$1 2026-12-25T11:00:00Z q-12ab34cd56"; }

failures=0
expect() { if [ "$2" = "$3" ]; then echo "passed: $1"; else echo "FAILED: $1: got '$2', not '$3'"; failures=$((failures + 1)); fi; }
armed() { grep -c 'enablePullRequestAutoMerge' "$ASKED" || true; }

run "$(line 1)"
expect "a yes to what was built when he was asked goes in line, at that commit, and the line is told" "$(armed) $(grep -c 'expectedHeadOid: "c1"' "$ASKED") $(grep -c 'level-branches.yml/dispatches' "$ASKED") $(cut -c1 "$work/told")" "1 1 1 +"
run "$(line 2)"; expect "a draft is taken out of draft first" "$(grep -oE 'markPullRequestReady|enablePullRequestAutoMerge' "$ASKED" | xargs)" "markPullRequestReady enablePullRequestAutoMerge"
run "$(line 3)" "$(line 8)"; expect "one in line or closed already is left alone and unsaid" "$(armed) $(grep -c . "$work/told" || true) $(grep -c dispatches "$ASKED" || true)" "0 0 0"
run "$(line 4)"; expect "one changed since he was asked needs a new yes" "$(armed) $(grep -c 'needs a new yes' "$work/told")" "0 1"
run "$(line 5)"; expect "one that has not passed stays" "$(armed) $(cut -c1 "$work/told")" "0 -"
run "$(line 6)" "$(line 9)"; expect "a stranger's change, or one not to main, stays" "$(armed) $(cut -c1 "$work/told" | xargs)" "0 - -"
run "$(line 7)" "$(line 1)"; expect "one GitHub refuses is said, and the next still goes" "$(cut -c1 "$work/told" | xargs) $(grep -c dispatches "$ASKED")" "- + 1"
run '1; touch ran 2026-12-25T11:00:00Z q-12ab34cd56' '$(touch ran) 2026-12-25T11:00:00Z q-12ab34cd56' '1 yesterday q-12ab34cd56'
expect "a line that is not a number, a time and an item asks GitHub nothing" "$(grep -c . "$ASKED" || true) $(find "$work" . -maxdepth 1 -name ran | wc -l)" "0 0"
[ "$failures" -eq 0 ] || exit 1
