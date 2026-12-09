set positional-arguments

runner := "dotnet run --project src/Veloce.Runner --"

default:
    @just --list --unsorted

compliance:
    dotnet scripts/compliance.cs

bench:
    dotnet scripts/bench.cs

bench-check:
    dotnet scripts/bench-check.cs

bench-speed runs="9":
    dotnet scripts/bench-speed.cs {{runs}}

bench-speed-threads threads="4" runs="9":
    dotnet scripts/bench-speed.cs {{runs}} {{threads}}

profile depth="":
    dotnet scripts/profile.cs {{depth}}

sprt *args:
    {{runner}} sprt "$@"

match *args:
    {{runner}} match "$@"

gauntlet *args:
    {{runner}} gauntlet "$@"

aws-build-image *args:
    {{runner}} aws build-image "$@"

aws-status *args:
    {{runner}} aws status "$@"

aws-cleanup *args:
    {{runner}} aws cleanup "$@"

promote-baseline:
    @test -z "$(git status --porcelain)" || { echo "Working tree is not clean. Commit or discard changes before promoting baseline."; exit 1; }
    git branch -f baseline HEAD

nnue *args:
    cargo run -q -r --manifest-path tools/nnue/Cargo.toml -- "$@"
