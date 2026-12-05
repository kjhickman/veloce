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

build_pulse() {
    build_cmake "$1" pulse "-include exception -include cstdint -include mutex"
    install -m 0755 "$1/build/src/main/cpp/pulse-1.6.1-cpp" "$2/$3"
}

build_goldfish() {
    git -C "$1" submodule update --init --depth=1 external/Fathom external/googletest
    sed -i 's/^include(CodeCoverage)/# include(CodeCoverage)/' "$1/CMakeLists.txt"
    build_cmake "$1" goldfish.x "-O3 -include cstdint -include limits -include stdexcept -include mutex"
    install -m 0755 "$1/build/goldfish.x" "$2/$3"
}

build_topple_021() {
    sed -i 's/-march=ivybridge/-march=x86-64-v3 -include cstring -include cstdint -include climits/' "$1/CMakeLists.txt"
    build_cmake "$1" Topple
    install -m 0755 "$1/build/Topple" "$2/$3"
}

build_blunder() (
    cd -- "$1/blunder"
    CGO_ENABLED=0 GOOS=linux GOARCH=amd64 GOAMD64=v3 go build -mod=readonly -o "$2/$3" .
)

build_topple_070() {
    build_cmake "$1" Topple_0.7.0_legacy
    install -m 0755 "$1/build/Topple_0.7.0_legacy" "$2/$3"
}

rows=$(jq -er '.engines[] | [.id, .source.repo, .source.commit] | @tsv' "$manifest")
while IFS=$'\t' read -r id repo commit; do
    case "$id" in
        pulse-1-6-1) build=build_pulse ;;
        goldfish-1-13-0) build=build_goldfish ;;
        topple-0-2-1) build=build_topple_021 ;;
        blunder-8-5-5) build=build_blunder ;;
        topple-0-7-0) build=build_topple_070 ;;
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
    else
        printf 'Missing license file for engine %s\n' "$id" >&2
        exit 1
    fi
    [[ -f "$destination/$id" && -x "$destination/$id" ]] || { printf 'Missing executable for engine %s\n' "$id" >&2; exit 1; }
done <<< "$rows"
