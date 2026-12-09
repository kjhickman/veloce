#!/usr/bin/env bash
set -euo pipefail

top=25
root=$(cd -- "$(dirname -- "$0")/.." && pwd)
engine=$("$root/scripts/publish-engine.sh" candidate)
dotnet tool restore --tool-manifest "$root/dotnet-tools.json" >/dev/null

mkdir -p "$root/artifacts/profiles"
trace=$root/artifacts/profiles/$(date +%Y%m%d-%H%M%S).nettrace
dotnet tool run dotnet-trace -- collect -o "$trace" -- "$engine" bench "$@"
dotnet tool run dotnet-trace -- report "$trace" topN -n "$top"
echo "trace: $trace"
