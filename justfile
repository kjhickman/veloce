runner := "dotnet run --project src/Veloce.Runner --"
nnue := "cargo run -q -r --manifest-path tools/nnue/Cargo.toml --"

default:
    @just --list --unsorted

test:
    dotnet test

publish-candidate:
    pwsh scripts/publish-engine.ps1 -Kind candidate

publish-baseline:
    pwsh scripts/publish-engine.ps1 -Kind baseline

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

check-pgn pgn:
    pwsh scripts/check-pgn.ps1 {{pgn}}

check-gauntlet-pgn pgn:
    pwsh scripts/check-pgn.ps1 {{pgn}} -AllowTimeForfeits

check-log log:
    pwsh scripts/check-log.ps1 {{log}}

sprt *args:
    {{runner}} sprt {{args}}

sprt-rounds rounds:
    {{runner}} sprt --rounds {{rounds}}

sprt-threads threads="4":
    {{runner}} sprt --engine-threads {{threads}}

sprt-tc tc="10+0.1":
    {{runner}} sprt --tc '{{tc}}'

sprt-nonreg *args:
    {{runner}} sprt --mode nonreg {{args}}

sprt-nonreg-tc tc="10+0.1":
    {{runner}} sprt --mode nonreg --tc '{{tc}}'

sprt-nonreg-threads threads="4":
    {{runner}} sprt --mode nonreg --engine-threads {{threads}}

sprt-dirty *args:
    {{runner}} sprt --dirty {{args}}

sprt-dirty-rounds rounds:
    {{runner}} sprt --dirty --rounds {{rounds}}

sprt-dirty-nonreg *args:
    {{runner}} sprt --dirty --mode nonreg {{args}}

sprt-dirty-nonreg-rounds rounds:
    {{runner}} sprt --dirty --mode nonreg --rounds {{rounds}}

sprt-dirty-threads threads="4":
    {{runner}} sprt --dirty --engine-threads {{threads}}

sprt-dirty-rounds-threads rounds threads="4":
    {{runner}} sprt --dirty --rounds {{rounds}} --engine-threads {{threads}}

sprt-dirty-nonreg-threads threads="4":
    {{runner}} sprt --dirty --mode nonreg --engine-threads {{threads}}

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

match-dirty *args:
    {{runner}} match --dirty {{args}}

match-aws *args:
    {{runner}} match --aws {{args}}

match-dirty-aws *args:
    {{runner}} match --aws --dirty {{args}}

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
    pwsh scripts/promote-baseline.ps1

nnue-train data id superbatches="40" lr-step="18" hidden="256":
    {{nnue}} train --data '{{data}}' --id '{{id}}' --hidden {{hidden}} --superbatches {{superbatches}} --lr-step {{lr-step}}

nnue-eval net fens scale="400":
    {{nnue}} eval --net '{{net}}' --fens '{{fens}}' --scale {{scale}}

nnue-sample data count="20":
    {{nnue}} sample --data '{{data}}' --count {{count}}
