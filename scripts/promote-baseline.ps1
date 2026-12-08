$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$ensureBaseline = Join-Path $PSScriptRoot 'ensure-baseline-worktree.ps1'

$status = & git -C $repoRoot status --porcelain
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($status) {
    throw "Working tree is not clean. Commit or discard changes before promoting baseline."
}

$commonDir = & git -C $repoRoot rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$mainRoot = (Resolve-Path (Split-Path $commonDir -Parent)).Path
$roots = @($mainRoot, $repoRoot) | Select-Object -Unique

foreach ($root in $roots) {
    & $ensureBaseline -RepoRoot $root
}

$old = & git -C $repoRoot rev-parse baseline
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$new = & git -C $repoRoot rev-parse HEAD
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& git -C $repoRoot branch -f baseline $new
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

foreach ($root in $roots) {
    & $ensureBaseline -RepoRoot $root
}

Write-Host "Promoted baseline: $old -> $new"
