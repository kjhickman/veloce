#!/bin/bash
set -uo pipefail
shutdown -h +30

log() { echo "CCRL $*" | tee -a /root/ccrl.log > /dev/ttyS0; }

log "start $(date -u +%FT%TZ)"
log "cpu $(lscpu | sed -n 's/^Model name:[[:space:]]*//p')"
log "nproc $(nproc) threads_per_core $(lscpu | sed -n 's/^Thread(s) per core:[[:space:]]*//p') kernel $(uname -r)"

mkdir -p /opt/ccrl && cd /opt/ccrl || exit 1
for attempt in 1 2 3; do
  curl -fsSL -o sf10.zip 'https://drive.usercontent.google.com/download?id=1pUdFrBcdfEwD1su1B7_Y4SBdxz1RdYIs&export=download&confirm=t' && break
  sleep 5
done
if ! echo "a14cf0298304c60c422598c647a6fe6b4a8c7ec289ea2029e0c66027b0d216d4  sf10.zip" | sha256sum -c - >/dev/null; then
  log "FAIL stockfish-10-linux.zip digest mismatch"
  exit 1
fi
python3 -I -m zipfile -e sf10.zip . && chmod +x stockfish-10-linux/Linux/*
sf=/opt/ccrl/stockfish-10-linux/Linux/stockfish_10_x64_modern

bench() { "$sf" bench 2>&1 >/dev/null | awk -F': *' '/^Total time/{t=$2} /^Nodes searched/{n=$2} END{print t, n}'; }

bench >/dev/null
for run in $(seq 1 10); do bench; done > idle.txt
log "idle-done"

workers=$(( $(nproc) - 1 ))
rm -rf loaded && mkdir loaded
for w in $(seq 1 "$workers"); do
  ( for run in $(seq 1 10); do bench; done > "loaded/$w.txt" ) &
done
wait
log "loaded-done workers $workers"

python3 -I - "$workers" <<'EOF' | while read -r line; do log "$line"; done
import glob, statistics, sys
def summary(label, rows):
    times = sorted(int(t) for t, _ in rows)
    nodes = sorted({n for _, n in rows})
    q = statistics.quantiles(times, n=10)
    print(f"{label} n={len(times)} median={statistics.median(times)} min={times[0]} p10={q[0]:.0f} p90={q[-1]:.0f} max={times[-1]} nodes={','.join(nodes)}")
summary("idle x64_modern", [line.split() for line in open("idle.txt")])
loaded, by_run = [], {}
for path in glob.glob("loaded/*.txt"):
    for i, line in enumerate(open(path)):
        t, n = line.split()
        loaded.append((t, n))
        by_run.setdefault(i, []).append(int(t))
summary(f"loaded x64_modern workers={sys.argv[1]}", loaded)
print("loaded-by-run medians " + " ".join(str(statistics.median(v)) for _, v in sorted(by_run.items())))
EOF
log "end $(date -u +%FT%TZ)"
