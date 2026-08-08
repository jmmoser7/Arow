# Run an AeroGH example workflow end to end in a fresh Rhino and report what every
# component produced.
#
#   .\Tests\LiveBench\Run-Workflow.ps1
#   .\Tests\LiveBench\Run-Workflow.ps1 -GhFile <path> -Reinstall
#   .\Tests\LiveBench\Run-Workflow.ps1 -Save        # rewrite the .gh after solving
#
# Rhino is driven through /runscript into a Python probe that loads Grasshopper as a
# plug-in and solves the definition headlessly. Nothing depends on the Grasshopper
# editor being visible, so the "Getting started with Grasshopper" splash and other
# canvas dialogs cannot stall the run.

param(
  [string]$GhFile = 'C:\Users\jmoser\source\Arow\ScriptParasiteForDebugging\03_Examples\TestCaseOne.gh',
  [switch]$Reinstall,
  [switch]$NoSolve,
  [switch]$Save,
  [int]$TimeoutSec = 1800
)

$ErrorActionPreference = 'Stop'

$repo    = 'C:\Users\jmoser\source\Arow'
$rhino   = 'C:\Program Files\Rhino 8\System\Rhino.exe'
$probe   = Join-Path $PSScriptRoot 'gh_workflow_probe.py'
$results = Join-Path $env:LOCALAPPDATA 'AeroGH_TestBench\results'
$report  = Join-Path $results 'workflow_probe.json'
$log     = Join-Path $results 'workflow_probe.log'
$target  = Join-Path $results 'workflow_target.txt'

if (-not (Test-Path $GhFile)) { throw "Workflow not found: $GhFile" }
if (-not (Test-Path $rhino))  { throw "Rhino not found: $rhino" }

Write-Host 'Closing Rhino...'
Get-Process Rhino -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 4

if ($Reinstall) {
  $src = Join-Path $repo 'bin\Debug\net7.0-windows\AeroGH.gha'
  $dst = Join-Path $env:APPDATA 'Grasshopper\Libraries\AeroGH.gha'
  for ($i = 0; $i -lt 30; $i++) {
    try { Copy-Item -Force $src $dst; break } catch { Start-Sleep -Seconds 1 }
  }
  Write-Host "Installed $((Get-Item $dst).LastWriteTime) -> $dst"
}

New-Item -ItemType Directory -Force -Path $results | Out-Null
Remove-Item $report, $log -Force -ErrorAction SilentlyContinue
Set-Content -Path $target -Value $GhFile -Encoding ASCII

$env:AEROGH_PROBE_NOSOLVE = if ($NoSolve) { '1' } else { '0' }
$env:AEROGH_PROBE_SAVE    = if ($Save)    { '1' } else { '0' }

if ($Save) {
  Copy-Item -Force $GhFile "$GhFile.bak"
  Write-Host "Backed up -> $GhFile.bak"
}

Write-Host "Launching Rhino on $GhFile"
Start-Process -FilePath $rhino -ArgumentList @('/nosplash', "/runscript=`"_-RunPythonScript ($probe)`"")

Write-Host "Waiting up to $TimeoutSec s..."
$deadline = (Get-Date).AddSeconds($TimeoutSec)
$seen = 0
while ((Get-Date) -lt $deadline) {
  Start-Sleep -Seconds 5
  if (Test-Path $log) {
    $lines = Get-Content $log
    if ($lines.Count -gt $seen) {
      $lines[$seen..($lines.Count - 1)] | ForEach-Object { Write-Host "  $_" }
      $seen = $lines.Count
    }
  }
  if (Test-Path $report) { Start-Sleep -Seconds 1; break }
  if (-not (Get-Process Rhino -ErrorAction SilentlyContinue)) {
    Write-Host 'Rhino exited.' -ForegroundColor Yellow
    break
  }
}

if (-not (Test-Path $report)) { throw "No report at $report" }

$data = Get-Content $report -Raw | ConvertFrom-Json
if ($data.error) { Write-Host "PROBE ERROR:`n$($data.error)" -ForegroundColor Red }

Write-Host ''
Write-Host "Document: $($data.document)   objects=$($data.objectCount)  settled=$($data.settled)"
Write-Host ('=' * 78)
foreach ($c in $data.components) {
  $flag = if ($c.messages.error) { 'ERROR  ' } elseif ($c.messages.warning) { 'WARN   ' } else { '       ' }
  Write-Host "$flag$($c.name) [$($c.nickname)]  $($c.message)"
  foreach ($lvl in 'error', 'warning', 'remark') {
    foreach ($m in $c.messages.$lvl) { Write-Host "    ${lvl}: $m" }
  }
  foreach ($i in $c.inputs) {
    if ($i.sources -gt 0) {
      Write-Host "    in  $($i.name) <- $($i.from -join ', ')   $(($i.sample -join ' | '))"
    }
  }
  foreach ($o in $c.outputs) {
    Write-Host "    out $($o.name) = $($o.count) item(s)  $(($o.sample -join ' | '))"
  }
}
Write-Host ('=' * 78)
Write-Host "Full report: $report"
