#!/usr/bin/env bash
# What a cloud worker runs before every push: the Linux twin of test.ps1, since a worker has no Windows and GitHub's build should never be the first compile.
# eve-interface's window and eve-service need Windows and are not built here, so GitHub's build and test stays the last word.
set -euo pipefail
cd "$(dirname "$0")/.."

if ! command -v dotnet >/dev/null 2>&1; then
    # SDK 10 by apt, since the compiler GitHub uses accepts calls SDK 8 refuses; tzdata so the time zone list is the real one.
    apt-get update -qq
    apt-get install -y -qq dotnet-sdk-10.0 tzdata >/dev/null
fi

python3 tools/check-linked-source.py
dotnet build eve-tests/eve-tests.csproj -nologo -v q
dotnet build eve-functions/eve-functions.csproj -nologo -v q

# eve-tests targets net8.0 and apt installs only the .NET 10 runtime; the graph's browser tests use the Chromium Playwright installs, if there is one.
export DOTNET_ROLL_FORWARD=Major
if [ -z "${EVE_GRAPH_BROWSER:-}" ]; then
    browser=$(ls -d /opt/pw-browsers/chromium-*/chrome-linux64/chrome 2>/dev/null | head -1 || true)
    [ -n "$browser" ] && export EVE_GRAPH_BROWSER="$browser"
fi
dotnet test eve-tests --no-build -nologo
