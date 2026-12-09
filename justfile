set positional-arguments

runner := "dotnet run --project src/Veloce.Runner --"

default:
    @just --list --unsorted

compliance:
    scripts/compliance.sh

bench:
    scripts/bench.sh

bench-check:
    scripts/bench-check.sh

bench-speed runs="9":
    scripts/bench-speed.sh {{runs}}

bench-speed-threads threads="4" runs="9":
    scripts/bench-speed.sh {{runs}} {{threads}}

profile depth="":
    scripts/profile.sh {{depth}}

sprt *args:
    {{runner}} sprt "$@"

sprt-nonreg *args:
    {{runner}} sprt --mode nonreg "$@"

sprt-dirty *args:
    {{runner}} sprt --dirty "$@"

sprt-dirty-nonreg *args:
    {{runner}} sprt --dirty --mode nonreg "$@"

sprt-aws *args:
    {{runner}} sprt --aws "$@"

sprt-dirty-aws *args:
    {{runner}} sprt --aws --dirty "$@"

sprt-nonreg-aws *args:
    {{runner}} sprt --aws --mode nonreg "$@"

sprt-dirty-nonreg-aws *args:
    {{runner}} sprt --aws --dirty --mode nonreg "$@"

match *args:
    {{runner}} match "$@"

match-aws *args:
    {{runner}} match --aws "$@"

gauntlet *args:
    {{runner}} gauntlet "$@"

gauntlet-aws *args:
    {{runner}} gauntlet --aws "$@"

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
