#!/usr/bin/env bash
set -euo pipefail

runs=${1:-9}
threads=${2:-1}
movetime=300
hash=16
warm_up_benches=2
min_median_ratio=1.015
min_agreeing_share=0.8
info_pattern=' nodes ([0-9]+) .*time ([0-9]+)'
root=$(cd -- "$(dirname -- "$0")/.." && pwd)

candidate=$("$root/scripts/publish-engine.sh" candidate)
baseline=$("$root/scripts/publish-engine.sh" baseline)

fens=()
while IFS= read -r fen; do
    fens+=("$fen")
done < <(sed -n 's/^[[:space:]]*"\(.*\)",$/\1/p' "$root/src/Veloce/Engine/BenchPositions.cs")

single_thread_bench() {
    local line i
    line=$({ for ((i = 0; i <= warm_up_benches; i++)); do echo bench; done; echo quit; } | "$1" |
        awk '/^Bench: [0-9]+ nodes [0-9]+ nps/ { line = $0 } END { print line }')
    [[ -n $line ]] || { printf '%s printed no Bench line.\n' "$1" >&2; exit 1; }
    read -r _ nodes _ nps _ <<<"$line"
}

send() {
    printf '%s\n' "$1" >&3
}

read_until() {
    local line
    while IFS= read -r line <&4; do
        [[ $line == "$1"* ]] && return
        if [[ $line =~ $info_pattern ]]; then
            last_nodes=${BASH_REMATCH[1]}
            last_time=${BASH_REMATCH[2]}
        fi
    done
    printf "Engine exited while waiting for '%s'.\n" "$1" >&2
    exit 1
}

threaded_bench() {
    local fifos engine fen elapsed=0
    fifos=$(mktemp -d)
    mkfifo "$fifos/in" "$fifos/out"
    "$1" <"$fifos/in" >"$fifos/out" &
    engine=$!
    exec 3>"$fifos/in" 4<"$fifos/out"
    rm -r "$fifos"

    send uci
    read_until uciok
    send "setoption name Hash value $hash"
    send "setoption name Threads value $threads"
    nodes=0
    for fen in "${fens[@]}"; do
        send ucinewgame
        send isready
        read_until readyok
        last_nodes=0
        last_time=0
        send "position fen $fen"
        send "go movetime $movetime"
        read_until bestmove
        nodes=$((nodes + last_nodes))
        elapsed=$((elapsed + last_time))
    done
    send quit
    exec 3>&- 4<&-
    wait "$engine"
    ((elapsed > 0)) || elapsed=1
    nps=$(((nodes * 1000 + elapsed / 2) / elapsed))
}

first_nodes=
measure() {
    if ((threads > 1)); then threaded_bench "$2"; else single_thread_bench "$2"; fi
    echo "run $run $1: $nodes nodes $nps nps"
    ((threads == 1)) || return 0
    if [[ -z $first_nodes ]]; then
        first_nodes=$nodes
    elif [[ $nodes != "$first_nodes" ]]; then
        echo 'bench changed: nps comparison is not valid, run SPRT'
        exit 0
    fi
}

if ((threads > 1)); then
    echo "$threads threads, Hash $hash, ${#fens[@]} bench positions at movetime $movetime. Nodes vary between runs, so only nps is compared."
fi

pairs=
for ((run = 1; run <= runs; run++)); do
    measure candidate "$candidate"
    candidate_nps=$nps
    measure baseline "$baseline"
    pairs+="$candidate_nps $nps"$'\n'
done
((threads > 1)) || echo "nodes: $first_nodes on every run"

printf '%s' "$pairs" | awk -v min_ratio="$min_median_ratio" -v share="$min_agreeing_share" '
    function sort(values, n,   i, j, value) {
        for (i = 2; i <= n; i++) {
            value = values[i]
            for (j = i - 1; j > 0 && values[j] > value; j--) values[j + 1] = values[j]
            values[j + 1] = value
        }
    }
    function median(sorted, n) {
        return n % 2 ? sorted[(n + 1) / 2] : (sorted[n / 2] + sorted[n / 2 + 1]) / 2
    }
    function group(number,   digits, grouped) {
        digits = sprintf("%.0f", number)
        while (length(digits) > 3) {
            grouped = "," substr(digits, length(digits) - 2) grouped
            digits = substr(digits, 1, length(digits) - 3)
        }
        return digits grouped
    }
    function describe(name, nps, n) {
        sort(nps, n)
        printf "%-9s: median %s nps (min %s, max %s, spread %s)\n", name, group(median(nps, n)), group(nps[1]), group(nps[n]), group(nps[n] - nps[1])
        return median(nps, n)
    }
    { candidate[NR] = $1; baseline[NR] = $2; ratio[NR] = $1 / $2 }
    END {
        runs = NR
        candidate_median = describe("candidate", candidate, runs)
        baseline_median = describe("baseline", baseline, runs)
        printf "median difference: %+.2f%%\n", (candidate_median / baseline_median - 1) * 100
        for (i = 1; i <= runs; i++) {
            printf "pair %d ratio: %.4f\n", i, ratio[i]
            if (ratio[i] > 1) faster++
            if (ratio[i] < 1) slower++
        }
        sort(ratio, runs)
        median_ratio = median(ratio, runs)
        required = int(share * runs)
        if (required < share * runs) required++
        printf "median ratio: %.4f, candidate faster in %d/%d pairs, slower in %d/%d, %d needed\n", median_ratio, faster, runs, slower, runs, required
        if (median_ratio >= min_ratio && faster >= required)
            printf "speedup: median ratio is at least %s and the candidate is faster in at least %d of %d pairs\n", min_ratio, required, runs
        else if (median_ratio <= 1 / min_ratio && slower >= required)
            printf "slowdown: median ratio is at most 1/%s and the candidate is slower in at least %d of %d pairs\n", min_ratio, required, runs
        else
            printf "inconclusive: needs median ratio of at least %s (or at most 1/%s) with at least %d of %d pairs agreeing\n", min_ratio, min_ratio, required, runs
    }'
