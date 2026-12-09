#!/usr/bin/env bash
set -euo pipefail

kind=${1:-}
root=$(cd -- "$(dirname -- "$0")/.." && pwd)

checkout_baseline() {
    local worktree=$root/worktrees/baseline status
    git -C "$root" rev-parse --verify --quiet baseline >/dev/null || git -C "$root" branch baseline HEAD
    if [[ ! -e $worktree ]]; then
        git -C "$root" worktree add --detach "$worktree" baseline
        return
    fi
    status=$(git -C "$worktree" status --porcelain) || { printf 'Existing baseline worktree is not a git worktree: %s\n' "$worktree" >&2; exit 1; }
    [[ -z $status ]] || { printf 'Baseline worktree has local changes: %s\n' "$worktree" >&2; exit 1; }
    git -C "$worktree" checkout --detach baseline
    git -C "$worktree" reset --hard baseline
}

case $kind in
    candidate) source=$root ;;
    baseline) checkout_baseline >&2; source=$root/worktrees/baseline ;;
    *) printf 'Usage: %s candidate|baseline\n' "$0" >&2; exit 2 ;;
esac

output=$root/artifacts/engines/$kind
if ! log=$(dotnet publish "$source/src/Veloce.Uci/Veloce.Uci.csproj" --configuration Release --use-current-runtime --self-contained true --output "$output" 2>&1); then
    printf '%s\n' "$log" >&2
    exit 1
fi

engine=$output/Veloce.Uci
[[ ${OS:-} != Windows_NT ]] || engine+=.exe
[[ -f $engine ]] || { printf 'Published engine was not found: %s\n' "$engine" >&2; exit 1; }
printf '%s\n' "$engine"
