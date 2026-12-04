$ErrorActionPreference = 'Stop'

$enginePath = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind candidate | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$fastchess = Get-Command fastchess, fast-chess -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $fastchess) { throw 'fastchess was not found on PATH.' }

& $fastchess --compliance $enginePath
exit $LASTEXITCODE
