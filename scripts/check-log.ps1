param(
    [Parameter(Mandatory = $true)]
    [string]$Log
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $Log)) {
    "check-log: FAIL, log was not found: $Log"
    exit 1
}

# The baseline may predate a move generation fix, so only the candidate's PV warnings fail the run.
$warnings = @(Select-String -LiteralPath $Log -Pattern '^Warning; Illegal PV move .* from candidate' -CaseSensitive)
if ($warnings.Count -gt 0) {
    "check-log: FAIL, $($warnings.Count) illegal PV move warnings from candidate in $Log"
    "first: $($warnings[0].Line)"
    exit 1
}

"check-log: pass, no illegal PV move warnings from candidate in $Log"
exit 0
