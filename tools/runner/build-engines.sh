#!/bin/bash
set -euo pipefail

[[ $# -eq 2 ]] || { printf 'Usage: %s <engines.json> <outDir>\n' "$0" >&2; exit 2; }
manifest=$1
mkdir -p -- "$2"
out_dir=$(cd -- "$2" && pwd)
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

build_cmake() {
    cmake -S "$1" -B "$1/build" -DCMAKE_BUILD_TYPE=Release -DCMAKE_CXX_FLAGS=-march=x86-64 -DCMAKE_POLICY_VERSION_MINIMUM=3.10
    cmake --build "$1/build" --target "$2"
}

build_pulse() {
    build_cmake "$1" pulse
    install -m 0755 "$1/build/src/main/cpp/pulse-1.6.1-cpp" "$2/$3"
}

build_cinnamon() {
    make -C "$1/src" cinnamon64-generic ARC=-march=x86-64
    install -m 0755 "$1/src/cinnamon" "$2/$3"
    git -C "$1" archive --format=tar.gz HEAD > "$2/source.tar.gz"
}

build_minimalchess() {
    sed -i 's|<TargetFramework>net5\.0</TargetFramework>|<TargetFramework>net11.0</TargetFramework>|' "$1"/*/*.csproj
    dotnet publish "$1/MinimalChessEngine/MinimalChessEngine.csproj" -c Release -r linux-x64 --self-contained true -o "$2"
    mv -- "$2/MinimalChessEngine" "$2/$3"
}

build_blunder() (
    cd -- "$1/blunder"
    CGO_ENABLED=0 GOOS=linux GOARCH=amd64 GOAMD64=v1 go build -mod=readonly -o "$2/$3" .
)

build_topple() {
    build_cmake "$1" Topple_0.7.0_legacy
    install -m 0755 "$1/build/Topple_0.7.0_legacy" "$2/$3"
}

rows=$(jq -er '.engines[] | [.id, .source.repo, .source.commit] | @tsv' "$manifest")
while IFS=$'\t' read -r id repo commit; do
    case "$id" in
        pulse-1-6-1) build=build_pulse ;;
        cinnamon-2-2a) build=build_cinnamon ;;
        minimalchess-0-6) build=build_minimalchess ;;
        blunder-8-5-5) build=build_blunder ;;
        topple-0-7-0) build=build_topple ;;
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
    install -m 0644 "$checkout/LICENSE" "$destination/LICENSE"
    [[ -f "$destination/$id" && -x "$destination/$id" ]] || { printf 'Missing executable for engine %s\n' "$id" >&2; exit 1; }
done <<< "$rows"
