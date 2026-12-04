param(
    [switch]$Dirty,
    [ValidateSet('gain', 'nonreg')]
    [string]$Mode = 'gain',
    [int]$Rounds = 10000,
    [int]$Concurrency = 0,
    [int]$EngineThreads = 1,
    [string]$Tc = '5+0.05'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')

$EngineThreads = [Math]::Max(1, $EngineThreads)

if ($Concurrency -le 0) {
    $cores = if ($IsMacOS) {
        sysctl -n hw.perflevel0.physicalcpu 2>$null
    } elseif ($IsWindows) {
        (Get-CimInstance Win32_Processor | Measure-Object -Property NumberOfCores -Sum).Sum
    }
    if (-not $cores) { $cores = [Environment]::ProcessorCount }
    $Concurrency = [Math]::Max(1, [int][Math]::Floor(([int]$cores - 1) / $EngineThreads))
}

$fastchess = Get-Command fastchess, fast-chess -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $fastchess) { throw 'fastchess was not found on PATH.' }

$sprt = @{
    gain = @{ Elo0 = 0; Elo1 = 10 }
    nonreg = @{ Elo0 = -10; Elo1 = 0 }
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

function Get-WorkingTreeHash {
    param([string]$Path)

    $realIndex = & git -C $Path rev-parse --path-format=absolute --git-path index
    if ($LASTEXITCODE -ne 0) { throw "Could not find the git index of $Path" }
    $scratchIndex = Join-Path ([System.IO.Path]::GetTempPath()) "veloce-sprt-index-$([guid]::NewGuid())"
    Copy-Item -LiteralPath $realIndex -Destination $scratchIndex
    $previousIndex = $env:GIT_INDEX_FILE
    try {
        $env:GIT_INDEX_FILE = $scratchIndex
        & git -C $Path add --all
        if ($LASTEXITCODE -ne 0) { throw "git add failed in $Path" }
        $tree = & git -C $Path write-tree
        if ($LASTEXITCODE -ne 0) { throw "git write-tree failed in $Path" }
        $tree
    }
    finally {
        $env:GIT_INDEX_FILE = $previousIndex
        Remove-Item -LiteralPath $scratchIndex -ErrorAction SilentlyContinue
    }
}

$candidateTree = Get-WorkingTreeHash $repoRoot
$baselineTree = Get-WorkingTreeHash (Join-Path $repoRoot 'worktrees/baseline')
$reuseKey = "Reuse key: candidate=$candidateTree baseline=$baselineTree mode=$Mode tc=$Tc rounds=$Rounds threads=$EngineThreads"

$resultDir = Join-Path $repoRoot 'artifacts/results/sprt'
New-Item -ItemType Directory -Path $resultDir -Force | Out-Null

$reusable = Get-ChildItem -LiteralPath $resultDir -Filter '*.log' |
    Sort-Object Name -Descending |
    Where-Object {
        (Select-String -LiteralPath $_.FullName -Pattern $reuseKey -SimpleMatch -Quiet) -and
        (Select-String -LiteralPath $_.FullName -Pattern '^SPRT result: ' -Quiet)
    } |
    Select-Object -First 1

if ($reusable) {
    "Reusing $($reusable.FullName): it tested the same candidate and baseline source with the same settings."
    $reuseKey
    Select-String -LiteralPath $reusable.FullName -Pattern '^(Elo|Games|Ptnml\(0-2\)|LLR):' | Select-Object -Last 4 | ForEach-Object { $_.Line }
    Select-String -LiteralPath $reusable.FullName -Pattern '^SPRT result: ' | Select-Object -Last 1 | ForEach-Object { $_.Line }
    exit 0
}

$candidate = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind candidate | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$baseline = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind baseline | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $fastchess --compliance $candidate
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $fastchess --compliance $baseline
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$timestamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$pgn = Join-Path $resultDir "$timestamp.pgn"
$log = Join-Path $resultDir "$timestamp.log"
$openings = Join-Path $repoRoot 'data/openings/8moves_v3.pgn'
if (-not (Test-Path $openings)) {
    throw "Opening file does not exist: $openings"
}

$arguments = @(
    '-engine', "name=candidate", "cmd=$candidate", 'proto=uci', "option.Threads=$EngineThreads",
    '-engine', "name=baseline", "cmd=$baseline", 'proto=uci', "option.Threads=$EngineThreads",
    '-each', "tc=$Tc", 'option.Hash=16',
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
$reuseKey | Tee-Object -FilePath $log -Append
if ($Dirty) {
    "Running dirty SPRT. A clean run reuses this result once a commit has the same source tree." | Tee-Object -FilePath $log -Append
}

& $fastchess @arguments 2>&1 | Tee-Object -FilePath $log -Append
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
    "SPRT failed: check-log found illegal PV moves." | Tee-Object -FilePath $log -Append
}
if ($fastchessExitCode -ne 0 -or $checkExitCode -ne 0 -or $logCheckExitCode -ne 0) { exit 1 }

$decision = Select-String -LiteralPath $log -Pattern 'SPRT \(.*\) completed - (H[01]) was accepted' | Select-Object -Last 1
if ($decision) {
    "SPRT result: $($decision.Matches[0].Groups[1].Value) accepted" | Tee-Object -FilePath $log -Append
}
exit 0
