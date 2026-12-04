param(
    [switch]$Dirty,
    [ValidateSet('gain', 'nonreg')]
    [string]$Mode = 'gain',
    [int]$Rounds = 10000,
    [int]$Concurrency = 0,
    [int]$EngineThreads = 1
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')

$EngineThreads = [Math]::Max(1, $EngineThreads)

if ($Concurrency -le 0) {
    $cores = if ($IsMacOS) { sysctl -n hw.perflevel0.physicalcpu 2>$null }
    if (-not $cores) { $cores = [Environment]::ProcessorCount }
    $Concurrency = [Math]::Max(1, [int][Math]::Floor(([int]$cores - 1) / $EngineThreads))
}

$sprt = @{
    gain = @{ Elo0 = 0; Elo1 = 10 }
    nonreg = @{ Elo0 = -5; Elo1 = 0 }
}[$Mode]

if (-not $Dirty) {
    $status = & git -C $repoRoot status --porcelain
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if ($status) {
        throw "Working tree is not clean. Commit changes or run 'just sprt-dirty'."
    }
}

& (Join-Path $PSScriptRoot 'ensure-baseline-worktree.ps1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$candidate = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind candidate | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$baseline = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind baseline | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

fastchess --compliance $candidate
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

fastchess --compliance $baseline
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$resultDir = Join-Path $repoRoot 'artifacts/results/sprt'
New-Item -ItemType Directory -Path $resultDir -Force | Out-Null
$pgn = Join-Path $resultDir "$timestamp.pgn"
$log = Join-Path $resultDir "$timestamp.log"
$openings = Join-Path $repoRoot 'data/openings/8moves_v3.pgn'
if (-not (Test-Path $openings)) {
    throw "Opening file does not exist: $openings"
}

$arguments = @(
    '-engine', "name=candidate", "cmd=$candidate", 'proto=uci', "option.Threads=$EngineThreads",
    '-engine', "name=baseline", "cmd=$baseline", 'proto=uci', "option.Threads=$EngineThreads",
    '-each', 'tc=10+0.1', 'option.Hash=16',
    '-rounds', "$Rounds",
    '-repeat',
    '-concurrency', "$Concurrency",
    '-openings', "file=$openings", 'format=pgn', 'order=random', 'plies=16',
    '-resign', 'movecount=3', 'score=1000', 'twosided=true',
    '-maxmoves', '200',
    '-sprt', "elo0=$($sprt.Elo0)", "elo1=$($sprt.Elo1)", 'alpha=0.05', 'beta=0.05', 'model=normalized',
    '-pgnout', "file=$pgn"
)

"SPRT mode: $Mode (elo0=$($sprt.Elo0) elo1=$($sprt.Elo1) model=normalized)" | Tee-Object -FilePath $log
"fastchess $($arguments -join ' ')" | Tee-Object -FilePath $log -Append
if ($Dirty) {
    "Running dirty SPRT. Result is not reproducible until rerun from a commit." | Tee-Object -FilePath $log -Append
}

fastchess @arguments 2>&1 | Tee-Object -FilePath $log -Append
$fastchessExitCode = $LASTEXITCODE

& (Join-Path $PSScriptRoot 'check-pgn.ps1') -Pgn $pgn | Tee-Object -FilePath $log -Append
$checkExitCode = $LASTEXITCODE

& (Join-Path $PSScriptRoot 'check-log.ps1') -Log $log | Tee-Object -FilePath $log -Append
$logCheckExitCode = $LASTEXITCODE

if ($fastchessExitCode -ne 0) {
    "SPRT failed: fastchess exited with code $fastchessExitCode." | Tee-Object -FilePath $log -Append
}
if ($checkExitCode -ne 0) {
    "SPRT failed: check-pgn found games that must not happen in a valid run." | Tee-Object -FilePath $log -Append
}
if ($logCheckExitCode -ne 0) {
    "SPRT failed: check-log found illegal PV moves from candidate." | Tee-Object -FilePath $log -Append
}
if ($fastchessExitCode -ne 0 -or $checkExitCode -ne 0 -or $logCheckExitCode -ne 0) { exit 1 }
exit 0
