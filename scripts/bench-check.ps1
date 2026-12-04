$ErrorActionPreference = 'Stop'

$bench = Join-Path $PSScriptRoot 'bench.ps1'

$candidate = & $bench -Kind candidate
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$baseline = & $bench -Kind baseline
# bench.ps1 exits 2 when the engine has no bench command.
if ($LASTEXITCODE -eq 2) {
    Write-Host "baseline has no bench command: compare bench once baseline is promoted past the commit that added it."
    exit 0
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host 'nps is information only. Compare it only when bench is unchanged.'
if ($candidate -eq $baseline) {
    Write-Host "bench unchanged ($candidate): no functional change, SPRT not needed"
} else {
    Write-Host "bench changed ($baseline -> $candidate): functional change, run SPRT"
}
