set positional-arguments

runner := "dotnet run --project src/Veloce.Runner --"

default:
    @just --list --unsorted

compliance:
    dotnet scripts/conventions.cs
    dotnet scripts/compliance.cs

bench:
    dotnet scripts/bench.cs

bench-check:
    dotnet scripts/bench-check.cs

bench-speed *args:
    {{runner}} bench-speed "$@"

bench-speed-threads threads="4" runs="9" *args:
    {{runner}} bench-speed --threads "$@"

microbench *args:
    dotnet run -c Release --project src/Veloce.Benchmarks -- "$@"

uci *args:
    dotnet scripts/uci.cs "$@"

profile *args:
    {{runner}} profile "$@"

sprt *args:
    {{runner}} sprt "$@"

match *args:
    {{runner}} match "$@"

gauntlet *args:
    {{runner}} gauntlet "$@"

spsa *args:
    {{runner}} spsa "$@"

status *args:
    {{runner}} status "$@"

remote *args:
    {{runner}} remote "$@"

promote-baseline:
    @test -z "$(git status --porcelain)" || { echo "Working tree is not clean. Commit or discard changes before promoting baseline."; exit 1; }
    git branch -f baseline HEAD

nnue_gpu := if os() == "macos" { "metal" } else { "cuda" }

nnue *args:
    cargo run -q -r --manifest-path tools/nnue/Cargo.toml --features {{nnue_gpu}} -- "$@"

nnue-fit-scale net fens="data/nnue/fit-fens.txt" centipawns="data/nnue/fit-target-cp.txt": (nnue "fit-scale" "--net" net "--fens" fens "--centipawns" centipawns)

nnue-evals fens="data/nnue/fit-fens.txt":
    @dotnet scripts/nnue-evals.cs "$1"

nnue-check net fens="data/nnue/cross-fens-kb10.txt":
    @dotnet scripts/nnue-evals.cs "$2" "$1"
