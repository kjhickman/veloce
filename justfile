runner := "dotnet run --project src/Veloce.Runner --"
nnue := "cargo run -q -r --manifest-path tools/nnue/Cargo.toml --"

default:
    @just --list --unsorted

test:
    dotnet test

compliance:
    pwsh scripts/compliance.ps1

bench:
    pwsh scripts/bench.ps1

bench-check:
    pwsh scripts/bench-check.ps1

bench-speed runs="9":
    pwsh scripts/bench-speed.ps1 -Runs {{runs}}

bench-speed-threads threads="4" runs="9":
    pwsh scripts/bench-speed.ps1 -Threads {{threads}} -Runs {{runs}}

profile depth="0":
    pwsh scripts/profile.ps1 -Depth {{depth}}

sprt *args:
    {{runner}} sprt {{args}}

sprt-nonreg *args:
    {{runner}} sprt --mode nonreg {{args}}

sprt-dirty *args:
    {{runner}} sprt --dirty {{args}}

sprt-dirty-nonreg *args:
    {{runner}} sprt --dirty --mode nonreg {{args}}

sprt-aws *args:
    {{runner}} sprt --aws {{args}}

sprt-dirty-aws *args:
    {{runner}} sprt --aws --dirty {{args}}

sprt-nonreg-aws *args:
    {{runner}} sprt --aws --mode nonreg {{args}}

sprt-dirty-nonreg-aws *args:
    {{runner}} sprt --aws --dirty --mode nonreg {{args}}

match *args:
    {{runner}} match {{args}}

match-aws *args:
    {{runner}} match --aws {{args}}

gauntlet *args:
    {{runner}} gauntlet {{args}}

gauntlet-aws *args:
    {{runner}} gauntlet --aws {{args}}

aws-build-image *args:
    {{runner}} aws build-image {{args}}

aws-status *args:
    {{runner}} aws status {{args}}

aws-cleanup *args:
    {{runner}} aws cleanup {{args}}

promote-baseline:
    @test -z "$(git status --porcelain)" || { echo "Working tree is not clean. Commit or discard changes before promoting baseline."; exit 1; }
    git branch -f baseline HEAD

nnue-train data id superbatches="40" lr-step="18" hidden="256":
    {{nnue}} train --data '{{data}}' --id '{{id}}' --hidden {{hidden}} --superbatches {{superbatches}} --lr-step {{lr-step}}

nnue-eval net fens scale="400":
    {{nnue}} eval --net '{{net}}' --fens '{{fens}}' --scale {{scale}}

nnue-sample data count="20":
    {{nnue}} sample --data '{{data}}' --count {{count}}
