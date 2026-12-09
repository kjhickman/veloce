#!/usr/bin/env bash
set -euo pipefail

kind=${1:-candidate}
engine=$("$(dirname -- "$0")/publish-engine.sh" "$kind")
line=$("$engine" bench | awk '/^Bench: [0-9]+ nodes/ { line = $0 } END { print line }')
[[ -n $line ]] || { printf '%s engine printed no Bench line.\n' "$kind" >&2; exit 1; }

printf '%s: %s\n' "$kind" "$line" >&2
read -r _ nodes _ <<<"$line"
printf '%s\n' "$nodes"
