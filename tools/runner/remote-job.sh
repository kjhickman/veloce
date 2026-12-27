#!/usr/bin/env bash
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
        if [[ ${VELOCE_DISABLE_WATCHDOG:-0} != 1 ]]; then
            read -r -a stage_stop <<< "${VELOCE_STAGE_STOP_CMD:-sudo -n /usr/bin/systemctl stop veloce-stage-watchdog.timer}"
            stop_status=0
            "${stage_stop[@]}" || stop_status=$?
            [[ $stop_status -eq 0 || $stop_status -eq 5 ]] || fail 'Cannot stop the stage watchdog. Refusing to start the worker.'
        fi

        cd -- "$job_dir"
        set +e
        "$WORKER_BIN" __execute "$run_id"
        worker_status=$?
        set -e
        if [[ ${VELOCE_DISABLE_WATCHDOG:-0} != 1 ]]; then
            read -r -a post_job <<< "${VELOCE_POST_JOB_CMD:-sudo -n /usr/bin/systemd-run --unit=veloce-post-job --on-active=900s /usr/sbin/shutdown -P now}"
            "${post_job[@]}" || printf 'Warning: Cannot arm the post-job shutdown timer.\n' >&2
        fi
        exit "$worker_status"
        ;;
    *)
        usage
        ;;
esac
