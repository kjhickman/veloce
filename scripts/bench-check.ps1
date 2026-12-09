$ErrorActionPreference = 'Stop'

$bench = Join-Path $PSScriptRoot 'bench.ps1'

$candidate = & $bench -Kind candidate
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$baseline = & $bench -Kind baseline
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host 'nps is information only. Compare it only when bench is unchanged.'
if ($candidate -eq $baseline) {
    Write-Host "bench unchanged ($candidate): no functional change, SPRT not needed"
} else {
    Write-Host "bench changed ($baseline -> $candidate): functional change, run SPRT"
    Write-Host '  meant to gain: just sprt-dirty-aws'
    Write-Host '  not meant to gain: just sprt-dirty-nonreg-aws'
    Write-Host '  touches shared thread state: also the same recipe with --engine-threads 4'
}
