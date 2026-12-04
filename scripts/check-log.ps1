param(
    [Parameter(Mandatory = $true)]
    [string]$Log
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path $Log)) {
    "check-log: FAIL, log was not found: $Log"
    exit 1
}

$warnings = @(Select-String -LiteralPath $Log -Pattern '^Warning; Illegal PV move' -CaseSensitive)
if ($warnings.Count -gt 0) {
    "check-log: FAIL, $($warnings.Count) illegal PV move warnings in $Log"
    "first: $($warnings[0].Line)"
    exit 1
}

"check-log: pass, no illegal PV move warnings in $Log"
exit 0
