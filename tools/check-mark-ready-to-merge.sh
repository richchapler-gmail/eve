#!/usr/bin/env bash
# Plays mark-ready-to-merge.sh against a stand-in for GitHub that keeps the marks it is given, so the gate to main is tried before a push.
# Usage: check-mark-ready-to-merge.sh
set -euo pipefail

tools=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir "$work/bin"

# A mark is a line, the newest of its name standing, as GitHub's combined status gives it; a commit with none answers an empty list.
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
if [ "$2" = -X ]; then
  for part in "$@"; do case "$part" in state=*) state=${part#*=} ;; context=*) context=${part#*=} ;; description=*) words=${part#*=} ;; esac; done
  sed -i "/^$context|/d" "$MARKS"; echo "$context|$state|$words" >> "$MARKS"; exit 0
fi
[ -e "$MARKS.silent" ] && exit 1
cat "$MARKS"
GH
chmod +x "$work/bin/gh"

failures=0
# check <what it covers> <the gate it must leave: success, pending, failure or none> <what ends, in order>; tried-red is a try that failed, unsaid one that gave up its turn.
check() {
  local covers="$1" expected="$2" gate ended; shift 2
  : > "$work/marks"
  for ended in "$@"; do
    case "$ended" in
      tried) sed -i '/^tried-on-test|/d' "$work/marks"; echo "tried-on-test|success|103 of 103 rows, answered 3 of 3" >> "$work/marks" ;;
      tried-red) sed -i '/^tried-on-test|/d' "$work/marks"; echo "tried-on-test|failure|failed on the test copy" >> "$work/marks"; ended=tried ;;
      unsaid) ended=tried ;;
    esac
    MARKS="$work/marks" PATH="$work/bin:$PATH" LOOK_AT_MARKS_SECONDS=0 bash "$tools/mark-ready-to-merge.sh" owner/repository abc "$ended" https://example.com > /dev/null
  done
  gate=$(grep '^build-and-test|' "$work/marks" | cut -d '|' -f 2) || gate=none
  if [ "$gate" = "$expected" ]; then echo "passed: $covers"; else echo "FAILED: $covers: the gate is $gate, not $expected"; failures=$((failures + 1)); fi
}

check "one built and not yet tried is held" pending built
check "one built, then tried, may merge" success built tried
check "one with nothing to publish, marked before its build ends, may merge once built" success tried built
check "one that failed its try is held" pending built tried-red
check "one whose try gave up its turn is held" pending built unsaid
check "one whose build failed is refused, tried or not" failure tried failed
check "one whose build passes on a rerun and is then tried may merge" success failed built tried
check "a pushed commit, whose try was started by hand, is given none" none tried
check "a build started by hand on one that may merge shuts the gate while it runs, so it can be put in line" pending built tried starting
check "and opens it as it ends" success built tried starting built
check "one stopped half way leaves the gate open, as it was" success built tried starting stopped
check "one that fails refuses the change" failure built tried starting failed
check "a try that ends well meanwhile leaves the gate to the build" pending built tried starting tried
check "one whose try failed meanwhile is not opened by stopping its build" pending built tried starting tried-red stopped
check "a first build shuts nothing as it starts" none starting
check "nor leaves a mark when it is stopped" none starting stopped
check "one built and not yet tried is still held when its build is stopped" pending built starting stopped
touch "$work/marks.silent"; check "one GitHub does not answer about is held, never read as tried" pending built tried

[ "$failures" -eq 0 ] || { echo "$failures failed"; exit 1; }
