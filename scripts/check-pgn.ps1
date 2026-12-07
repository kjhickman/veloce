param(
    [Parameter(Mandatory = $true)]
    [string]$Pgn,
    [switch]$AllowTimeForfeits
)

$ErrorActionPreference = 'Stop'

$badTermination = if ($AllowTimeForfeits) { 'illegal move|abandoned|stall|disconnect' } else { 'time forfeit|illegal move|abandoned|stall|disconnect' }
$badLabel = if ($AllowTimeForfeits) { 'illegal move, crash or stall' } else { 'time forfeit, illegal move, crash or stall' }

if (-not (Test-Path $Pgn)) {
    "check-pgn: FAIL, PGN was not found: $Pgn"
    exit 1
}

$games = [System.Collections.Generic.List[object]]::new()
foreach ($line in Get-Content -LiteralPath $Pgn) {
    if ($line.StartsWith('[Event ', [StringComparison]::Ordinal)) {
        $games.Add([pscustomobject]@{ Game = $games.Count + 1; Round = ''; White = ''; Black = ''; Termination = '' })
    } elseif ($games.Count -gt 0 -and $line -match '^\[(Round|White|Black|Termination) "(.*)"\]$') {
        $games[-1].($Matches[1]) = $Matches[2]
    }
}

$offending = @($games | Where-Object { $_.Termination -match $badTermination })
if ($offending.Count -gt 0) {
    "check-pgn: FAIL, $($offending.Count) of $($games.Count) games ended by $badLabel in $Pgn"
    $offending | Format-Table -AutoSize | Out-String -Stream | Where-Object { $_ }
    exit 1
}

"check-pgn: pass, $($games.Count) games with no $badLabel in $Pgn"
exit 0
