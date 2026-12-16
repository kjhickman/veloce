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

build_ethereal_1275() {
    make -C "$1/src" pext CC="$cc" CFLAGS="-O3 -std=gnu11 -Wall -Wextra -Wshadow -DNDEBUG -flto -march=x86-64-v3"
    install -m 0755 "$1/src/Ethereal" "$2/$3"
}

build_smallbrain_70() {
    make -C "$1/src" CXX="$cxx" NATIVE="-march=x86-64-v3" -j"$(nproc)"
    install -m 0755 "$1/src/smallbrain" "$2/$3"
}

build_altair_700() {
    make -C "$1" CXX="$cxx" CXXFLAGS="-O3 -std=c++20 -march=x86-64-v3 -Wall -Wextra -pedantic -DNDEBUG -flto -pthread"
    install -m 0755 "$1/Altair" "$2/$3"
}

build_lizard_112() {
    local net
    net=$(<"$1/network.txt")
    curl -fsSL -o "$1/$net.bin" "https://github.com/liamt19/lizard-nets/releases/download/$net/$net.bin"
    printf '%s  %s\n' 99a74482dd6a4df7ad8ae23b4653ed9c5daeec1a8db59cbc40cc71d830e3c955 "$1/$net.bin" | sha256sum -c -
    "$cxx" -std=c++20 -O3 -funroll-loops -march=x86-64-v3 -fPIC -shared -o "$1/HorsieBindings.so" "$1/Bindings/SIMD.cpp"
    dotnet publish "$1/Lizard.csproj" -c Release -r linux-x64 --self-contained -o "$1/publish" -p:EVALFILE="$net.bin"
    install -m 0755 "$1/publish/Lizard" "$2/$3"
    install -m 0755 "$1/HorsieBindings.so" "$2/HorsieBindings.so"
}

build_stockfish_19() {
    make -C "$1/src" build ARCH=x86-64-bmi2 COMP=gcc CXX="$cxx" -j"$(nproc)"
    install -m 0755 "$1/src/stockfish" "$2/$3"
}

rows=$(jq -er '.engines[] | [.id, .source.repo, .source.commit] | @tsv' "$manifest")
while IFS=$'\t' read -r id repo commit; do
    case "$id" in
        ethereal-12-75) build=build_ethereal_1275 ;;
        smallbrain-7-0) build=build_smallbrain_70 ;;
        altair-7-0-0) build=build_altair_700 ;;
        lizard-11-2) build=build_lizard_112 ;;
        stockfish-19) build=build_stockfish_19 ;;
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
    license=
    for name in LICENSE LICENCE LICENSE.md COPYING.txt Copying.txt; do
        [[ -f "$checkout/$name" ]] && { license=$name; break; }
    done
    [[ -n $license ]] || { printf 'Missing license file for engine %s\n' "$id" >&2; exit 1; }
    install -m 0644 "$checkout/$license" "$destination/LICENSE"
    [[ -f "$destination/$id" && -x "$destination/$id" ]] || { printf 'Missing executable for engine %s\n' "$id" >&2; exit 1; }
done <<< "$rows"
