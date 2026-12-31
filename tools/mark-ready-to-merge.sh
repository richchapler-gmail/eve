#!/usr/bin/env bash
# Opens main's gate for a change level branches started, the commit status build-and-test, only once its build and its try have both passed on that very
# commit. The build and the test deploy each run it as they end, and each writes its own mark before it looks for the other's, so the last one opens it.
# decision-a-leveled-change-merges-only-once-its-own-commit-was-tried
# A build started by hand on a commit whose gate stands open shuts it until that build ends, since GitHub takes a change into the line only while something
# is still to pass; one stopped half way leaves it open, as it was. decision-a-build-started-by-hand-shuts-the-gate-while-it-runs
# Usage: mark-ready-to-merge.sh <owner/repo> <commit> <what just happened: starting, stopped, built, failed or tried> <the run's address>
set -euo pipefail

repository="$1"; commit="$2"; ended="$3"; address="$4"
built="built, waiting for its try on the test copy"
again="tried, and being built again"
opened="built and tried on the test copy"

post() { gh api -X POST "repos/$repository/statuses/$commit" -f state="$1" -f context=build-and-test -f target_url="$address" -f description="$2" --silent; }
marks_now() { gh api "repos/$repository/commits/$commit/status?per_page=100" --jq '.statuses[] | "\(.context)|\(.state)|\(.description)"'; }

case "$ended" in
  # Only an open gate is shut, so a first build leaves no mark that nothing would clear.
  starting)
    marks=$(marks_now) || marks=""
    if grep -q '^build-and-test|success|' <<< "$marks"; then post pending "$again"; echo "build-and-test: pending until this build ends"; else echo "build-and-test: left as it is"; fi
    exit 0 ;;
  stopped)
    marks=$(marks_now) || marks=""
    if grep -qxF "build-and-test|pending|$again" <<< "$marks" && grep -q '^tried-on-test|success|' <<< "$marks"; then post success "$opened"; echo "build-and-test: success again, since the build was stopped"; else echo "build-and-test: left as it is"; fi
    exit 0 ;;
  failed) post failure "build and test failed"; echo "build-and-test: failure"; exit 0 ;;
  built) post pending "$built" ;;
  tried) ;;
  *) echo "::error::mark-ready-to-merge.sh: $ended is not starting, stopped, built, failed or tried"; exit 1 ;;
esac

# Asked three times, since a mark just written can take a moment to be read back. A pushed commit has no built mark, and its gate stays shut.
for look in 1 2 3; do
  marks=$(marks_now) || marks=""
  if grep -qxF "build-and-test|pending|$built" <<< "$marks" && grep -q '^tried-on-test|success|' <<< "$marks"; then
    post success "$opened"; echo "build-and-test: success, built and tried"; exit 0
  fi
  [ "$look" = 3 ] || sleep "${LOOK_AT_MARKS_SECONDS:-3}"
done
echo "build-and-test: not opened, since this commit is not both built by level branches and tried"
