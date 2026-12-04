param(
    [ValidateSet('candidate', 'baseline')]
    [string]$Kind = 'candidate'
)

$ErrorActionPreference = 'Stop'

$enginePath = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind $Kind | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$output = & $enginePath bench
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$line = $output | Where-Object { $_ -match '^Bench: \d+ nodes' } | Select-Object -Last 1
if (-not $line) {
    Write-Host "$Kind engine printed no Bench line."
    exit 1
}

Write-Host "${Kind}: $line"
$line -match '(\d+) nodes' | Out-Null
[int64]$Matches[1]
exit 0
