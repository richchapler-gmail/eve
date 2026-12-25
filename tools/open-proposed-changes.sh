#!/usr/bin/env bash
# Opens each change the worker wrote as a draft pull request on a dated branch of its own. The words of a change are text throughout: nothing it holds is run,
# and no part of it reaches a command but as an argument. Usage: open-proposed-changes.sh <folder of changes> <folder holding eve-deploy, built from main>
# decision-the-worker-proposes-code-and-holds-no-key
set -euo pipefail
cd "$(dirname "$0")/.."
folder=$1 deploy=$2
shopt -s nullglob

opened=$(gh api "repos/{owner}/{repo}/pulls?state=all&per_page=100" --jq '.[].body // ""')
for change in "$folder"/*.json; do
    id=$(basename "$change" .json)
    [[ $id =~ ^[0-9a-f]{32}$ ]] || continue
    if grep -qF "change $id" <<< "$opened"; then echo "proposed: $id is open or has been"; continue; fi
    git checkout --quiet --force --detach origin/main
    if ! said=$(dotnet "$deploy/eve-deploy.dll" apply-change "$change" "$PWD" 2>&1); then echo "::warning title=Proposed change::$id was not opened: ${said//$'\n'/ }"; git checkout --quiet --force .; continue; fi
    { read -r item; read -r title; read -r does; } <<< "$said"
    # Named as start-change.sh names one, but not pushed until it holds the change, so one that fails leaves nothing behind.
    minutes=0
    while :; do
        branch=$(TZ=America/Chicago date -d "+$minutes minutes" +%Y%m%d%H%M)
        git ls-remote --exit-code --heads origin "$branch" >/dev/null 2>&1 || git show-ref --quiet "refs/heads/$branch" || break
        minutes=$((minutes + 1))
    done
    git checkout --quiet -b "$branch"
    if ! EVE_DRAFT="$id" bash tools/finish-change.sh "$item" "$title" "$does"; then echo "::warning title=Proposed change::$id for $item was not opened"; git checkout --quiet --force .; continue; fi
    # A push by this workflow's own token starts nothing, so its build and test is started here.
    gh api -X POST "repos/{owner}/{repo}/actions/workflows/build-and-test.yml/dispatches" -f ref="$branch"
done
git checkout --quiet --force --detach origin/main
