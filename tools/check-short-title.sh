#!/usr/bin/env bash
# Whether a pull request's title reads as every line of work does, a category, a colon and at most four words, "Security: Your Press Only"; the build
# number at its end is left out. Its first line of description is the sentence shown beneath. Usage: check-short-title.sh <title>
# decision-every-line-opens-with-a-category-and-a-few-words
set -euo pipefail
cd "$(dirname "$0")/.."

title=$(sed -E 's/ *\(build [0-9.]+\) *$//' <<< "$1")
words=$(grep -oE "^        new\\(\"[A-Za-z' ]+\"" eve-interface/Deploy/SubjectIcons.cs | sed -E "s/.*\"([A-Za-z' ]+)\"/\\1/" | paste -sd'|')
if grep -qE "^($words|GitHub): *[^ ]+( +[^ ]+){0,3} *$" <<< "$title"; then echo "title: $title"; exit 0; fi
echo "title: \"$title\" is not a category, a colon and at most four words, such as \"Security: Your Press Only\"; the categories are ${words//|/, }, GitHub"
exit 1
