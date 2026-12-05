#!/bin/bash
set -euo pipefail
export LC_ALL=C
unset TAR_OPTIONS

WORK_ROOT="${VELOCE_WORK_ROOT:-/work}"
WORKER_BIN="${VELOCE_WORKER_BIN:-/opt/veloce/worker/Veloce.Runner}"

usage() {
    printf 'Usage: %s stage <runId> <attempt> | run <runId>\n' "$0" >&2
    exit 2
}

fail() {
    printf '%s\n' "$1" >&2
    exit 1
}

[[ $# -ge 2 && $2 =~ ^[0-9]{8}-[0-9]{6}-[0-9a-f]{8}$ ]] || usage
run_id=$2
job_dir="$WORK_ROOT/$run_id"

case "$1" in
    stage)
        [[ $# -eq 3 && $3 =~ ^[1-9][0-9]*$ ]] || usage
        attempt=$3
        archive="$WORK_ROOT/$run_id.$attempt.tar.gz"
        partial="$archive.partial"

        if [[ -f "$job_dir/job.json" ]]; then
            rm -f -- "$partial"
            exit 0
        fi

        staging="$WORK_ROOT/.stage-$run_id-$attempt"
        payload="$staging/$run_id"
        mkdir -- "$staging"
        trap 'rm -rf -- "$staging"; rm -f -- "$archive"' EXIT
        mv -f -- "$partial" "$archive"

        entries=$(tar -tzf "$archive")
        while IFS= read -r entry; do
            [[ $entry != /* && /$entry/ != */../* ]] || fail "Unsafe job archive path: $entry"
        done <<< "$entries"

        entries=$(tar -tvzf "$archive")
        while IFS= read -r entry; do
            [[ $entry == -* || $entry == d* ]] || fail "Unsupported job archive entry: $entry"
        done <<< "$entries"

        mkdir -- "$payload"
        tar --no-same-owner --no-same-permissions -xzf "$archive" -C "$payload"
        [[ -f "$payload/job.json" && -f "$payload/engines/candidate/Veloce.Uci" ]] || fail 'Job archive is missing job.json or the candidate executable.'
        for executable in "$payload"/engines/*/Veloce.Uci; do
            [[ -f "$executable" ]] || fail 'Job archive contains an invalid engine executable.'
            chmod 0755 "$executable"
        done

        if ! error=$(mv -f -- "$payload" "$WORK_ROOT" 2>&1); then
            [[ -f "$job_dir/job.json" ]] || fail "Cannot publish staged job $run_id. $error"
        fi
        ;;
    run)
        [[ $# -eq 2 ]] || usage
        [[ -f "$job_dir/job.json" ]] || fail "Job $run_id is not staged."
        mkdir -- "$job_dir/.claimed"
        cd -- "$job_dir"
        set +e
        "$WORKER_BIN" __execute "$run_id"
        worker_status=$?
        set -e
        grace="${VELOCE_WATCHDOG_GRACE:-900}"
        if [[ -d /proc && $grace =~ ^[1-9][0-9]*$ ]]; then
            (
                sleep "$grace"
                for cmdline in /proc/[0-9]*/cmdline; do
                    pid=${cmdline#/proc/}
                    pid=${pid%/cmdline}
                    [[ $pid -gt 1 ]] || continue
                    cmd=$(tr '\0' ' ' < "$cmdline" 2>/dev/null || true)
                    if [[ $cmd =~ ^/bin/sleep\ [0-9]+\ $ ]]; then
                        kill -TERM "$pid" 2>/dev/null || true
                    fi
                done
            ) </dev/null >/dev/null 2>&1 &
        fi
        exit "$worker_status"
        ;;
    *)
        usage
        ;;
esac
