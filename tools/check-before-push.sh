#!/usr/bin/env bash
# What a cloud worker runs before every push: the Linux twin of test.ps1, since a worker has no Windows and GitHub's build should never be the first compile.
# eve-interface's window needs Windows and is not built here, and eve-service is compiled but its panel is not drawn, so GitHub's build and test stays
# the last word.
set -euo pipefail
cd "$(dirname "$0")/.."

# First, since it takes no time and a mark left in a file fails everything after it in some other name.
bash tools/check-merge-markers.sh
git fetch --quiet origin main
bash tools/check-skip-marks.sh
python3 tools/join-changelog.py --check

# Asked by version, not by the command alone, so a session that already has SDK 10 still gets the .NET 8 eve runs on.
if ! dotnet --list-runtimes 2>/dev/null | grep '^Microsoft.NETCore.App 8\.' >/dev/null || ! dotnet --list-sdks | grep '^10\.' >/dev/null; then
    # SDK 10 by apt, since the compiler GitHub uses accepts calls SDK 8 refuses; tzdata so the time zone list is the real one.
    apt-get update -qq
    apt-get install -y -qq dotnet-sdk-10.0 dotnet-runtime-8.0 tzdata >/dev/null
fi

python3 tools/check-linked-source.py
# Said rather than failed until the Query Optimizer runs, since nobody else may pass a query; then both here and on GitHub it takes --strict.
python3 tools/check-query-reader.py
python3 tools/check-queries.py
# Said rather than failed, since a commit can still be made: without the lines What's New names nobody, and a title that
# names no category draws eve's own e.
git log --format=%B origin/main..HEAD | grep -qE "^About: [A-Za-z' ]+$" || echo "about: no commit here says what the change is about; add a line such as 'About: Interface' to one, its words in eve-interface/Deploy/SubjectIcons.cs"
git log --format=%B origin/main..HEAD | grep -qE '^By: [A-Za-z0-9 ]+$' || echo "by: no commit here says who made the change; add a line such as 'By: Developer 1' to one"
# The branch's pull request, once there is one GitHub will tell of; before that its title is checked by whoever writes it.
title=$(gh api "repos/{owner}/{repo}/pulls?state=open&head={owner}:$(git branch --show-current)" --jq '.[0].title // ""' 2>/dev/null || true)
[ -z "$title" ] || bash tools/check-short-title.sh "$title"
bash tools/check-wait-for-test-instance.sh
bash tools/check-level-branches.sh
bash tools/check-mark-ready-to-merge.sh
bash tools/check-finish-change.sh
bash tools/check-open-proposed-changes.sh
bash tools/check-put-approved-live.sh
dotnet build eve-tests/eve-tests.csproj -nologo -v q
dotnet build eve-functions/eve-functions.csproj -nologo -v q
# Compiles on Linux against the Windows reference pack from the package site.
dotnet build eve-service/eve-service.csproj -nologo -v q -p:EnableWindowsTargeting=true

# eve-interface has no implicit usings while every project built above has them, so a file missing a using compiles here and fails GitHub's build;
# a throwaway twin of eve-deploy compiles the linked files as eve-interface does.
twin=eve-deploy-explicit-usings
rm -rf "$twin"
trap 'rm -rf "$twin"' EXIT
mkdir "$twin"
sed -e 's#<ImplicitUsings>enable#<ImplicitUsings>disable#' -e 's#<OutputType>Exe#<OutputType>Library#' \
    -e 's#</PropertyGroup>#  <EnableDefaultCompileItems>false</EnableDefaultCompileItems>\n  </PropertyGroup>#' eve-deploy/eve-deploy.csproj > "$twin/$twin.csproj"
dotnet build "$twin/$twin.csproj" -nologo -v q

# The graph's browser tests use the Chromium Playwright installs, if there is one.
if [ -z "${EVE_GRAPH_BROWSER:-}" ]; then
    browser=$(ls -d /opt/pw-browsers/chromium-*/chrome-linux64/chrome 2>/dev/null | head -1 || true)
    [ -n "$browser" ] && export EVE_GRAPH_BROWSER="$browser"
fi
dotnet test eve-tests --no-build -nologo
