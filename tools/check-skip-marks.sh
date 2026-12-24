#!/usr/bin/env bash
# Names each commit since main whose words tell GitHub to start nothing, since every commit's words go into the one merged onto main, which then
# has no build and no deploy: decision-a-merge-nothing-deploys-is-started-by-the-line
# Half-done work is pushed as it is: a push is built and never tried until its pull request is set to merge itself. A branch that holds one is pushed again as a new branch with one commit of clean words.
# Usage: check-skip-marks.sh [the branch it is for, origin/main when left out]
set -euo pipefail

base="${1:-origin/main}"
marks='\[(skip ci|ci skip|no ci|skip actions|actions skip)\]|^skip-checks: *true'
marked=""
for commit in $(git rev-list "$base..HEAD"); do
  if git log -1 --format=%B "$commit" | grep -qiE "$marks"; then marked="$marked$(git log -1 --format='%h %s' "$commit")"$'\n'; fi
done
if [ -z "$marked" ]; then echo "skip marks: none"; exit 0; fi
echo "These commits hold a mark that would keep GitHub from putting the change live once merged; cut a new branch with clean words. Half-done work needs no mark, since a push takes no turn on the test copy:"
printf '%s' "$marked"
exit 1
