param(
    [Parameter(Mandatory = $true)]
    [string]$Fens,
    [string]$EvalFile
)

$ErrorActionPreference = 'Stop'

$enginePath = & (Join-Path $PSScriptRoot 'publish-engine.ps1') -Kind candidate | Select-Object -Last 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$positions = @(Get-Content $Fens | ForEach-Object Trim | Where-Object { $_ })
$commands = @(
    if ($EvalFile) { "setoption name EvalFile value $(Resolve-Path $EvalFile)" }
    foreach ($fen in $positions) { "position fen $fen"; 'eval' }
    'quit'
)

$output = $commands | & $enginePath
$errors = @($output | Where-Object { $_ -like 'info string *' })
if ($errors) { throw ($errors -join [Environment]::NewLine) }

$scores = @($output | ForEach-Object { if ($_ -match '^nnue (-?\d+) ') { $Matches[1] } })
if ($scores.Count -ne $positions.Count) {
    throw "Expected $($positions.Count) evals, got $($scores.Count)."
}

$scores
