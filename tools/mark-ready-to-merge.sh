#!/usr/bin/env bash
# Opens main's gate for a change level branches started, the commit status build-and-test, only once its build and its try have both passed on that very
# commit. The build and the test deploy each run it as they end, and each writes its own mark before it looks for the other's, so the last one opens it.
# decision-a-leveled-change-merges-only-once-its-own-commit-was-tried
# Usage: mark-ready-to-merge.sh <owner/repo> <commit> <what just ended: built, failed or tried> <the run's address>
set -euo pipefail

repository="$1"; commit="$2"; ended="$3"; address="$4"
built="built, waiting for its try on the test copy"

post() { gh api -X POST "repos/$repository/statuses/$commit" -f state="$1" -f context=build-and-test -f target_url="$address" -f description="$2" --silent; }

case "$ended" in
  failed) post failure "build and test failed"; echo "build-and-test: failure"; exit 0 ;;
  built) post pending "$built" ;;
  tried) ;;
  *) echo "::error::mark-ready-to-merge.sh: $ended is not built, failed or tried"; exit 1 ;;
esac

# Asked three times, since a mark just written can take a moment to be read back. A pushed commit has no built mark, and its own check is its gate.
for look in 1 2 3; do
  marks=$(gh api "repos/$repository/commits/$commit/status?per_page=100" --jq '.statuses[] | "\(.context)|\(.state)|\(.description)"') || marks=""
  if grep -qxF "build-and-test|pending|$built" <<< "$marks" && grep -q '^tried-on-test|success|' <<< "$marks"; then
    post success "built and tried on the test copy"; echo "build-and-test: success, built and tried"; exit 0
  fi
  [ "$look" = 3 ] || sleep "${LOOK_AT_MARKS_SECONDS:-3}"
done
echo "build-and-test: not opened, since this commit is not both built by level branches and tried"
