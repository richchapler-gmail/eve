#!/usr/bin/env bash
# Names each line where a merge left its marks unsettled, since git add takes a file as settled with them still in it.
# A line of equals signs is not looked for, since ordinary text can hold one. Reads the working tree, where the marks are before the commit.
set -euo pipefail
cd "$(dirname "$0")/.."

found=0
marked=$(git grep -nE '^(<<<<<<<|>>>>>>>) ') || found=$?
# git grep answers 1 for nothing found and more for a failure to look, which is never read as clean.
if [ "$found" -gt 1 ]; then echo "merge markers not checked: git grep failed"; exit "$found"; fi
if [ "$found" -eq 1 ]; then echo "merge markers: none"; exit 0; fi
echo "A merge is half finished; settle these lines and remove the marks:"
echo "$marked"
exit 1
