param(
    [int]$Depth = 0,
    [int]$Top = 25
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')

$enginePath = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind candidate | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& dotnet tool restore --tool-manifest (Join-Path $repoRoot 'dotnet-tools.json') | Out-Null
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$profileDir = Join-Path $repoRoot 'artifacts/profiles'
New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
$trace = Join-Path $profileDir "$(Get-Date -Format 'yyyyMMdd-HHmmss').nettrace"

$benchArgs = @('bench')
if ($Depth -gt 0) { $benchArgs += "$Depth" }

& dotnet tool run dotnet-trace -- collect -o $trace -- $enginePath @benchArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& dotnet tool run dotnet-trace -- report $trace topN -n $Top
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

"trace: $trace"
