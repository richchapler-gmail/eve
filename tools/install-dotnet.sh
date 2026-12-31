#!/usr/bin/env bash
# What eve's build and tests need on a fresh Linux machine, each asked for by version, since a machine that has one part may still lack another.
set -euo pipefail

if dotnet --list-sdks 2>/dev/null | grep '^10\.' >/dev/null && dotnet --list-runtimes | grep '^Microsoft.AspNetCore.App 8\.' >/dev/null \
    && dotnet --list-runtimes | grep '^Microsoft.NETCore.App 8\.' >/dev/null; then
    exit 0
fi
# SDK 10 by apt, since the compiler GitHub uses accepts calls SDK 8 refuses; ASP.NET 8, which the function app runs on, brings the .NET 8 eve runs
# on with it; tzdata so the time zone list is the real one.
apt-get update -qq
apt-get install -y -qq dotnet-sdk-10.0 aspnetcore-runtime-8.0 tzdata >/dev/null
