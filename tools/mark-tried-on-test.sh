#!/usr/bin/env bash
# Posts the commit status tried-on-test, the mark that says a commit was tried on the test copy: green with what was tried, or when it has nothing
# to publish; red when its try failed; and nothing at all when it was not tried, so a check that requires it keeps waiting.
# decision-a-commit-is-marked-tried-only-when-it-was-tried
# Usage: mark-tried-on-test.sh <owner/repo> <commit> <the job's status> <given up: true or empty> <nothing to publish: true or empty> <what the deploy said> <the run's address>
set -euo pipefail

repository="$1"; commit="$2"; job="$3"; given_up="$4"; nothing_to_publish="$5"; said="$6"; address="$7"

state=""
if [ "$nothing_to_publish" = true ]; then
  state=success; words="nothing to publish"
elif [ "$given_up" != true ] && [ -s "$said" ]; then
  rows=$(grep -oE '[0-9]+ of [0-9]+ rows' "$said" | tail -1) || rows=""
  answered=$(grep -oE 'test answered [0-9]+ of [0-9]+' "$said" | tail -1 | sed 's/^test //') || answered=""
  if [ "$job" != success ]; then
    state=failure; words="failed on the test copy, ${rows:-no rows}, ${answered:-asked nothing}"
  # A deploy that says neither found no test copy or was not let ask it, which passes the job and tries nothing.
  elif [ -n "$rows" ] && [ -n "$answered" ]; then
    state=success; words="$rows, $answered"
  fi
fi

if [ -z "$state" ]; then echo "tried-on-test: not marked, since it was not tried"; exit 0; fi
gh api -X POST "repos/$repository/statuses/$commit" -f state="$state" -f context=tried-on-test -f target_url="$address" -f description="$words" --silent
echo "tried-on-test: $state, $words"
