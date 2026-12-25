#!/usr/bin/env bash
# Begins a developer's change: what the build needs, and a branch named for this minute, Central, from today's main.
set -euo pipefail
cd "$(dirname "$0")/.."

if [ -n "$(git status --porcelain)" ]; then
    echo "start-change: there is unfinished work here; finish it or put it aside first"; exit 1
fi
if ! command -v dotnet >/dev/null 2>&1; then
    apt-get update -qq
    apt-get install -y -qq dotnet-sdk-10.0 dotnet-runtime-8.0 tzdata >/dev/null
fi
git fetch --quiet origin main

# Several start in one minute, and two on one branch would write over each other.
minutes=0
while :; do
    branch=$(TZ=America/Chicago date -d "+$minutes minutes" +%Y%m%d%H%M)
    git ls-remote --exit-code --heads origin "$branch" >/dev/null 2>&1 || break
    minutes=$((minutes + 1))
done
git checkout --quiet -b "$branch" origin/main
git push --quiet -u origin "$branch"
echo "start-change: on $branch, from main at $(git rev-parse --short HEAD)"
