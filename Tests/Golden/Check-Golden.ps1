<#
.SYNOPSIS
    Regression gate for the engine refactor.

.DESCRIPTION
    Rebuilds the plugin and the harness, checks the neutral boundary resolver against the
    patch-assignment algorithm it replaced, runs the unit checks over the scaling, lattice
    placement and VTK decode, then regenerates the OpenFOAM case text and diffs it against
    the committed baseline.

    The baseline is the whole point: the intent layer is meant to change how the case is
    described, not what OpenFOAM is finally told, so any difference here is either a bug or
    a deliberate change that needs the baseline re-blessed with -Update.

.EXAMPLE
    ./Check-Golden.ps1
    ./Check-Golden.ps1 -Update
#>
[CmdletBinding()]
param(
    [switch]$Update
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$harness = Join-Path $PSScriptRoot 'bin\Debug\net48\GoldenHarness.exe'
$gha = Join-Path $repo 'bin\Debug\net48\AeroGH.gha'
$baseline = Join-Path $PSScriptRoot 'baseline'
$candidate = Join-Path $PSScriptRoot 'candidate'

Write-Host 'Building plugin...' -ForegroundColor Cyan
dotnet build (Join-Path $repo 'AeroGH.csproj') -f net48 -v q --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'plugin build failed' }

Write-Host 'Building harness...' -ForegroundColor Cyan
dotnet build (Join-Path $PSScriptRoot 'GoldenHarness.csproj') -v q --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'harness build failed' }

Write-Host 'Checking boundary resolver equivalence...' -ForegroundColor Cyan
& $harness equiv $gha
if ($LASTEXITCODE -ne 0) { throw 'boundary resolver diverged from the legacy patch map' }

Write-Host 'Running unit checks...' -ForegroundColor Cyan
& $harness unit $gha
if ($LASTEXITCODE -ne 0) { throw 'unit checks failed' }

$target = if ($Update) { $baseline } else { $candidate }
Write-Host 'Writing OpenFOAM case text...' -ForegroundColor Cyan
& $harness golden $gha $target
if ($LASTEXITCODE -ne 0) { throw 'golden generation failed' }

if ($Update) {
    Write-Host 'Baseline updated.' -ForegroundColor Yellow
    exit 0
}

$differences = @()
$baseFiles = Get-ChildItem $baseline -Recurse -File |
    ForEach-Object { $_.FullName.Substring($baseline.Length + 1) }
$newFiles = Get-ChildItem $candidate -Recurse -File |
    ForEach-Object { $_.FullName.Substring($candidate.Length + 1) }

foreach ($missing in ($baseFiles | Where-Object { $newFiles -notcontains $_ })) {
    $differences += "removed: $missing"
}
foreach ($added in ($newFiles | Where-Object { $baseFiles -notcontains $_ })) {
    $differences += "added:   $added"
}
foreach ($shared in ($baseFiles | Where-Object { $newFiles -contains $_ })) {
    $a = Get-FileHash (Join-Path $baseline $shared) -Algorithm SHA256
    $b = Get-FileHash (Join-Path $candidate $shared) -Algorithm SHA256
    if ($a.Hash -ne $b.Hash) { $differences += "changed: $shared" }
}

if ($differences.Count -eq 0) {
    Write-Host "golden: $($baseFiles.Count) files identical to baseline" -ForegroundColor Green
    exit 0
}

Write-Host "golden: $($differences.Count) difference(s) from baseline" -ForegroundColor Red
$differences | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
Write-Host ''
Write-Host 'Inspect with:' -ForegroundColor Yellow
Write-Host "  git diff --no-index `"$baseline`" `"$candidate`"" -ForegroundColor Yellow
Write-Host 'Re-bless with: ./Check-Golden.ps1 -Update' -ForegroundColor Yellow
exit 1
