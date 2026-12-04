param(
    [int]$Runs = 5,
    [string]$BaselinePath
)

$ErrorActionPreference = 'Stop'

function Invoke-Bench([string]$EnginePath) {
    $output = 'quit' | & $EnginePath bench
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $line = $output | Where-Object { $_ -match '^Bench: (\d+) nodes (\d+) nps' } | Select-Object -Last 1
    if (-not $line) { return $null }
    $line -match '^Bench: (\d+) nodes (\d+) nps' | Out-Null
    [pscustomobject]@{ Nodes = [int64]$Matches[1]; Nps = [int64]$Matches[2] }
}

function Get-Median([int64[]]$Values) {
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

$results = @{ candidate = @(); baseline = @() }
for ($run = 1; $run -le $Runs; $run++) {
    foreach ($side in @(@{ Name = 'candidate'; Path = $candidatePath }, @{ Name = 'baseline'; Path = $BaselinePath })) {
        $bench = Invoke-Bench $side.Path
        if (-not $bench) {
            Write-Host "$($side.Name) has no bench command: compare bench once baseline is promoted past the commit that added it."
            exit 0
        }
        Write-Host "run ${run} $($side.Name): $($bench.Nodes) nodes $($bench.Nps) nps"
        if ($results.candidate.Count -gt 0 -and $bench.Nodes -ne $results.candidate[0].Nodes) {
            Write-Host 'bench changed: nps comparison is not valid, run SPRT'
            exit 0
        }
        $results[$side.Name] += $bench
    }
}
Write-Host "nodes: $($results.candidate[0].Nodes) on every run"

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

if ($stats.candidate.Min -gt $stats.baseline.Max) {
    Write-Host "speedup: candidate min nps is above baseline max nps over $Runs runs each"
} elseif ($stats.candidate.Max -lt $stats.baseline.Min) {
    Write-Host "slowdown: candidate max nps is below baseline min nps over $Runs runs each"
} else {
    Write-Host "inconclusive: candidate min nps is not above baseline max nps over $Runs runs each"
}
exit 0
