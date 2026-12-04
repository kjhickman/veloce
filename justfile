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

profile depth="0":
    pwsh scripts/profile.ps1 -Depth {{depth}}

check-pgn pgn:
    pwsh scripts/check-pgn.ps1 {{pgn}}

check-log log:
    pwsh scripts/check-log.ps1 {{log}}

sprt:
    pwsh scripts/sprt.ps1

sprt-rounds rounds:
    pwsh scripts/sprt.ps1 -Rounds {{rounds}}

sprt-threads threads:
    pwsh scripts/sprt.ps1 -EngineThreads {{threads}}

sprt-nonreg:
    pwsh scripts/sprt.ps1 -Mode nonreg

sprt-dirty:
    pwsh scripts/sprt.ps1 -Dirty

sprt-dirty-rounds rounds:
    pwsh scripts/sprt.ps1 -Dirty -Rounds {{rounds}}

sprt-dirty-nonreg:
    pwsh scripts/sprt.ps1 -Dirty -Mode nonreg

sprt-dirty-nonreg-rounds rounds:
    pwsh scripts/sprt.ps1 -Dirty -Mode nonreg -Rounds {{rounds}}

sprt-dirty-threads threads:
    pwsh scripts/sprt.ps1 -Dirty -EngineThreads {{threads}}

sprt-dirty-rounds-threads rounds threads:
    pwsh scripts/sprt.ps1 -Dirty -Rounds {{rounds}} -EngineThreads {{threads}}

promote-baseline:
    pwsh scripts/promote-baseline.ps1
