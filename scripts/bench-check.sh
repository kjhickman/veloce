#!/usr/bin/env bash
set -euo pipefail

scripts=$(dirname -- "$0")
candidate=$("$scripts/bench.sh" candidate)
baseline=$("$scripts/bench.sh" baseline)

echo 'nps is information only. Compare it only when bench is unchanged.'
if [[ $candidate == "$baseline" ]]; then
    echo "bench unchanged ($candidate): no functional change, SPRT not needed"
else
    echo "bench changed ($baseline -> $candidate): functional change, run SPRT"
    echo '  meant to gain: just sprt --aws --dirty'
    echo '  not meant to gain: just sprt --aws --dirty --mode nonreg'
    echo '  touches shared thread state: also the same command with --engine-threads 4'
fi
