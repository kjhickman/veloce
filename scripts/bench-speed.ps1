param(
    [int]$Runs = 5,
    [string]$BaselinePath,
    [int]$Threads = 1,
    [int]$MoveTime = 300,
    [int]$Hash = 16,
    [int]$WarmUpBenches = 2
)

$ErrorActionPreference = 'Stop'

function Invoke-Bench([string]$EnginePath) {
    $output = (@('bench') * ($WarmUpBenches + 1)) + 'quit' | & $EnginePath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $line = $output | Where-Object { $_ -match '^Bench: (\d+) nodes (\d+) nps' } | Select-Object -Last 1
    if (-not $line) { throw "$EnginePath printed no Bench line." }
    $line -match '^Bench: (\d+) nodes (\d+) nps' | Out-Null
    [pscustomobject]@{ Nodes = [int64]$Matches[1]; Nps = [int64]$Matches[2] }
}

function Send-Line($Process, [string]$Line) {
    $Process.StandardInput.WriteLine($Line)
    $Process.StandardInput.Flush()
}

function Read-Until($Process, [string]$Prefix) {
    while ($true) {
        $line = $Process.StandardOutput.ReadLine()
        if ($null -eq $line) { throw "Engine exited while waiting for '$Prefix'." }
        if ($line.StartsWith($Prefix, [StringComparison]::Ordinal)) { return $line }
        if ($line -match ' nodes (\d+) .*time (\d+)') { $script:lastNodes = [int64]$Matches[1]; $script:lastTime = [int64]$Matches[2] }
    }
}

function Invoke-ThreadedBench([string]$EnginePath) {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new($EnginePath)
    $startInfo.RedirectStandardInput = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.UseShellExecute = $false
    $process = [System.Diagnostics.Process]::Start($startInfo)
    try {
        Send-Line $process 'uci'
        Read-Until $process 'uciok' | Out-Null
        Send-Line $process "setoption name Hash value $Hash"
        Send-Line $process "setoption name Threads value $Threads"
        $nodes = 0L
        $time = 0L
        foreach ($fen in $fens) {
            Send-Line $process 'ucinewgame'
            Send-Line $process 'isready'
            Read-Until $process 'readyok' | Out-Null
            $script:lastNodes = 0L
            $script:lastTime = 0L
            Send-Line $process "position fen $fen"
            Send-Line $process "go movetime $MoveTime"
            Read-Until $process 'bestmove' | Out-Null
            $nodes += $script:lastNodes
            $time += $script:lastTime
        }
        [pscustomobject]@{ Nodes = $nodes; Nps = [int64]($nodes * 1000 / [Math]::Max(1, $time)) }
    }
    finally {
        if (-not $process.HasExited) {
            Send-Line $process 'quit'
            $process.WaitForExit(5000) | Out-Null
        }
        $process.Dispose()
    }
}

function Get-Median([double[]]$Values) {
    $sorted = $Values | Sort-Object
    $mid = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return [double]$sorted[$mid] }
    ([double]$sorted[$mid - 1] + [double]$sorted[$mid]) / 2
}

$candidatePath = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind candidate | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if (-not $BaselinePath) {
    $BaselinePath = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind baseline | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$fens = @(Select-String -LiteralPath (Join-Path $PSScriptRoot '../src/Veloce/Engine/BenchPositions.cs') -Pattern '^\s*"(.+)",$' |
    ForEach-Object { $_.Matches[0].Groups[1].Value })
if ($Threads -gt 1) {
    Write-Host "$Threads threads, Hash $Hash, $($fens.Count) bench positions at movetime $MoveTime. Nodes vary between runs, so only nps is compared."
}

$results = @{ candidate = @(); baseline = @() }
for ($run = 1; $run -le $Runs; $run++) {
    foreach ($side in @(@{ Name = 'candidate'; Path = $candidatePath }, @{ Name = 'baseline'; Path = $BaselinePath })) {
        $bench = if ($Threads -gt 1) { Invoke-ThreadedBench $side.Path } else { Invoke-Bench $side.Path }
        Write-Host "run ${run} $($side.Name): $($bench.Nodes) nodes $($bench.Nps) nps"
        if ($Threads -eq 1 -and $results.candidate.Count -gt 0 -and $bench.Nodes -ne $results.candidate[0].Nodes) {
            Write-Host 'bench changed: nps comparison is not valid, run SPRT'
            exit 0
        }
        $results[$side.Name] += $bench
    }
}
if ($Threads -eq 1) { Write-Host "nodes: $($results.candidate[0].Nodes) on every run" }

$stats = @{}
foreach ($name in 'candidate', 'baseline') {
    $nps = [int64[]]@($results[$name] | ForEach-Object Nps)
    $stats[$name] = [pscustomobject]@{
        Median = Get-Median $nps
        Min = ($nps | Measure-Object -Minimum).Minimum
        Max = ($nps | Measure-Object -Maximum).Maximum
    }
    Write-Host ("{0,-9}: median {1:N0} nps (min {2:N0}, max {3:N0}, spread {4:N0})" -f $name, $stats[$name].Median, $stats[$name].Min, $stats[$name].Max, ($stats[$name].Max - $stats[$name].Min))
}

$diff = ($stats.candidate.Median / $stats.baseline.Median - 1) * 100
Write-Host ("median difference: {0:+0.00;-0.00}%" -f $diff)

$minMedianRatio = 1.015
$minAgreeingShare = 0.8
$ratios = [double[]]@(for ($i = 0; $i -lt $Runs; $i++) { $results.candidate[$i].Nps / $results.baseline[$i].Nps })
for ($i = 0; $i -lt $Runs; $i++) { Write-Host ("pair {0} ratio: {1:0.0000}" -f ($i + 1), $ratios[$i]) }
$medianRatio = Get-Median $ratios
$faster = @($ratios | Where-Object { $_ -gt 1 }).Count
$slower = @($ratios | Where-Object { $_ -lt 1 }).Count
$required = [int][Math]::Ceiling($minAgreeingShare * $Runs)
Write-Host ("median ratio: {0:0.0000}, candidate faster in {1}/{2} pairs, slower in {3}/{2}, {4} needed" -f $medianRatio, $faster, $Runs, $slower, $required)

if ($medianRatio -ge $minMedianRatio -and $faster -ge $required) {
    Write-Host "speedup: median ratio is at least $minMedianRatio and the candidate is faster in at least $required of $Runs pairs"
} elseif ($medianRatio -le 1 / $minMedianRatio -and $slower -ge $required) {
    Write-Host "slowdown: median ratio is at most 1/$minMedianRatio and the candidate is slower in at least $required of $Runs pairs"
} else {
    Write-Host "inconclusive: needs median ratio of at least $minMedianRatio (or at most 1/$minMedianRatio) with at least $required of $Runs pairs agreeing"
}
exit 0
