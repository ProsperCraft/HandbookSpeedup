#!/usr/bin/env bash
# Builds the mod and runs the test groups side by side.
# VINTAGE_STORY = game folder, MODS = folder of mod zips, QUESTLINE = questline.dll with its dependencies,
# ACA = ACulinaryArtillery.dll.
set -eu
cd "$(dirname "$0")"
: "${VINTAGE_STORY:?}" "${MODS:?}" "${QUESTLINE:?}" "${ACA:?}"
dotnet build tests/Tests.csproj -c Release --nologo -v q
T=tests/bin/Release/net10.0/Tests
$T lang & a=$!
$T questline & b=$!
$T crash & c=$!
$T cache & d=$!
wait $a; wait $b; wait $c; wait $d
