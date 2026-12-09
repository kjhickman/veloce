#!/usr/bin/env bash
set -euo pipefail

engine=$("$(dirname -- "$0")/publish-engine.sh" candidate)
for fastchess in fastchess fast-chess; do
    command -v "$fastchess" >/dev/null && exec "$fastchess" --compliance "$engine"
done
echo 'fastchess was not found on PATH.' >&2
exit 1
