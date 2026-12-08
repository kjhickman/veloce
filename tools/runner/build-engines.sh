#!/bin/bash
set -euo pipefail

[[ $# -eq 2 ]] || { printf 'Usage: %s <engines.json> <outDir>\n' "$0" >&2; exit 2; }
manifest=$1
mkdir -p -- "$2"
out_dir=$(cd -- "$2" && pwd)
cc=${CC:-gcc}
cxx=${CXX:-g++}
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

build_cmake() {
    cmake -S "$1" -B "$1/build" \
        -DCMAKE_BUILD_TYPE=Release \
        -DCMAKE_SYSTEM_NAME=Linux \
        -DCMAKE_SYSTEM_PROCESSOR=x86_64 \
        -DCMAKE_C_COMPILER="$cc" \
        -DCMAKE_CXX_COMPILER="$cxx" \
        -DCMAKE_C_FLAGS="-march=x86-64-v3" \
        -DCMAKE_CXX_FLAGS="-march=x86-64-v3 ${3:-}" \
        -DCMAKE_POLICY_VERSION_MINIMUM=3.10
    cmake --build "$1/build" --target "$2" -j"$(nproc)"
}

build_topple_075() {
    build_cmake "$1" Topple_0.7.5_legacy
    install -m 0755 "$1/build/Topple_0.7.5_legacy" "$2/$3"
}

build_stash() {
    CFLAGS=-Wno-error=maybe-uninitialized make -C "$1/src" EXE=stash-bot CC="$cc" ARCH=x86-64-bmi2 EXT_OFLAGS="-march=x86-64-v3" -j"$(nproc)"
    install -m 0755 "$1/src/stash-bot" "$2/$3"
}

build_weiss_20() {
    make -C "$1/src" basic CC="$cc" CFLAGS="-std=gnu11 -Wall -Wextra -Wshadow -O3 -flto -march=x86-64-v3 -DUSE_PEXT"
    install -m 0755 "$1/src/weiss" "$2/$3"
}

build_ethereal_1275() {
    make -C "$1/src" pext CC="$cc" CFLAGS="-O3 -std=gnu11 -Wall -Wextra -Wshadow -DNDEBUG -flto -march=x86-64-v3"
    install -m 0755 "$1/src/Ethereal" "$2/$3"
}

build_smallbrain_70() {
    make -C "$1/src" CXX="$cxx" NATIVE="-march=x86-64-v3" -j"$(nproc)"
    install -m 0755 "$1/src/smallbrain" "$2/$3"
}

rows=$(jq -er '.engines[] | [.id, .source.repo, .source.commit] | @tsv' "$manifest")
while IFS=$'\t' read -r id repo commit; do
    case "$id" in
        stash-32-0) build=build_stash ;;
        weiss-2-0) build=build_weiss_20 ;;
        topple-0-7-5) build=build_topple_075 ;;
        ethereal-12-75) build=build_ethereal_1275 ;;
        smallbrain-7-0) build=build_smallbrain_70 ;;
        *) printf 'No build recipe for engine %s\n' "$id" >&2; exit 1 ;;
    esac
    [[ $commit =~ ^[0-9a-f]{40}$ ]] || { printf 'Invalid commit for engine %s\n' "$id" >&2; exit 1; }

    checkout="$scratch/$id"
    destination="$out_dir/$id"
    mkdir -- "$checkout" "$destination"
    git -C "$checkout" init --quiet
    git -C "$checkout" fetch --quiet --depth=1 -- "$repo" "$commit"
    git -C "$checkout" checkout --quiet --detach FETCH_HEAD
    [[ $(git -C "$checkout" rev-parse HEAD) == "$commit" ]]

    "$build" "$checkout" "$destination" "$id"
    if [[ -f "$checkout/LICENSE" ]]; then
        install -m 0644 "$checkout/LICENSE" "$destination/LICENSE"
    elif [[ -f "$checkout/LICENCE" ]]; then
        install -m 0644 "$checkout/LICENCE" "$destination/LICENSE"
    elif [[ -f "$checkout/COPYING.txt" ]]; then
        install -m 0644 "$checkout/COPYING.txt" "$destination/LICENSE"
    else
        printf 'Missing license file for engine %s\n' "$id" >&2
        exit 1
    fi
    [[ -f "$destination/$id" && -x "$destination/$id" ]] || { printf 'Missing executable for engine %s\n' "$id" >&2; exit 1; }
done <<< "$rows"
