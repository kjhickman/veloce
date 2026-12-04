runner := "dotnet run --project src/Veloce.Runner --"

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

bench-speed runs="5":
    pwsh scripts/bench-speed.ps1 -Runs {{runs}}

bench-speed-threads threads="4" runs="5":
    pwsh scripts/bench-speed.ps1 -Threads {{threads}} -Runs {{runs}}

profile depth="0":
    pwsh scripts/profile.ps1 -Depth {{depth}}

check-pgn pgn:
    pwsh scripts/check-pgn.ps1 {{pgn}}

check-log log:
    pwsh scripts/check-log.ps1 {{log}}

sprt:
    {{runner}} sprt

sprt-rounds rounds:
    {{runner}} sprt --rounds {{rounds}}

sprt-threads threads="4":
    {{runner}} sprt --engine-threads {{threads}}

sprt-tc tc="10+0.1":
    {{runner}} sprt --tc '{{tc}}'

sprt-nonreg:
    {{runner}} sprt --mode nonreg

sprt-nonreg-tc tc="10+0.1":
    {{runner}} sprt --mode nonreg --tc '{{tc}}'

sprt-nonreg-threads threads="4":
    {{runner}} sprt --mode nonreg --engine-threads {{threads}}

sprt-dirty:
    {{runner}} sprt --dirty

sprt-dirty-rounds rounds:
    {{runner}} sprt --dirty --rounds {{rounds}}

sprt-dirty-nonreg:
    {{runner}} sprt --dirty --mode nonreg

sprt-dirty-nonreg-rounds rounds:
    {{runner}} sprt --dirty --mode nonreg --rounds {{rounds}}

sprt-dirty-threads threads="4":
    {{runner}} sprt --dirty --engine-threads {{threads}}

sprt-dirty-rounds-threads rounds threads="4":
    {{runner}} sprt --dirty --rounds {{rounds}} --engine-threads {{threads}}

sprt-dirty-nonreg-threads threads="4":
    {{runner}} sprt --dirty --mode nonreg --engine-threads {{threads}}

sprt-fly *args:
    {{runner}} sprt --fly {{args}}

sprt-dirty-fly *args:
    {{runner}} sprt --fly --dirty {{args}}

sprt-nonreg-fly *args:
    {{runner}} sprt --fly --mode nonreg {{args}}

sprt-dirty-nonreg-fly *args:
    {{runner}} sprt --fly --dirty --mode nonreg {{args}}

gauntlet *args:
    {{runner}} gauntlet {{args}}

gauntlet-fly *args:
    {{runner}} gauntlet --fly {{args}}

fly-build-image *args:
    {{runner}} fly build-image {{args}}

fly-status *args:
    {{runner}} fly status {{args}}

fly-cleanup *args:
    {{runner}} fly cleanup {{args}}

promote-baseline:
    pwsh scripts/promote-baseline.ps1
