# Drive a live Rhino + Grasshopper session from PowerShell.
#
#   . .\Tests\LiveBench\Gh-Bridge.ps1
#   Start-GhBridge -Reinstall
#   Invoke-GhPy 'result = doc.ObjectCount'
#   Get-GhCanvas -Path C:\tmp\canvas.png
#
# Snippets are written to disk and executed inside Rhino on the UI thread by
# gh_bridge.py, so unlike the ScriptParasite /eval endpoint they may contain
# quotes, backslashes and newlines.

$script:GhRepo    = 'C:\Users\jmoser\source\Arow'
$script:GhRhino   = 'C:\Program Files\Rhino 8\System\Rhino.exe'
$script:GhRoot    = Join-Path $env:LOCALAPPDATA 'AeroGH_TestBench\bridge'
$script:GhIn      = Join-Path $script:GhRoot 'in'
$script:GhOut     = Join-Path $script:GhRoot 'out'
$script:GhReady   = Join-Path $script:GhRoot 'ready.txt'
$script:GhTarget  = Join-Path $script:GhRoot 'target.txt'
$script:GhLog     = Join-Path $script:GhRoot 'bridge.log'

function Start-GhBridge {
  param(
    [string]$GhFile,
    [switch]$Reinstall,
    [int]$TimeoutSec = 240
  )

  Get-Process Rhino -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep -Seconds 4

  if ($Reinstall) {
    $src = Join-Path $script:GhRepo 'bin\Debug\net7.0-windows\AeroGH.gha'
    $dst = Join-Path $env:APPDATA 'Grasshopper\Libraries\AeroGH.gha'
    for ($i = 0; $i -lt 30; $i++) {
      try { Copy-Item -Force $src $dst; break } catch { Start-Sleep -Seconds 1 }
    }
    Write-Host "Installed $((Get-Item $dst).LastWriteTime)"
  }

  New-Item -ItemType Directory -Force -Path $script:GhIn, $script:GhOut | Out-Null
  Remove-Item $script:GhReady, $script:GhLog -Force -ErrorAction SilentlyContinue
  Get-ChildItem $script:GhIn, $script:GhOut -File -ErrorAction SilentlyContinue |
    Remove-Item -Force -ErrorAction SilentlyContinue

  if ($GhFile) {
    if (-not (Test-Path $GhFile)) { throw "Definition not found: $GhFile" }
    Set-Content -Path $script:GhTarget -Value $GhFile -Encoding ASCII
  } else {
    Remove-Item $script:GhTarget -Force -ErrorAction SilentlyContinue
  }

  $probe = Join-Path $PSScriptRoot 'gh_bridge.py'
  Start-Process -FilePath $script:GhRhino `
    -ArgumentList @('/nosplash', "/runscript=`"_-RunPythonScript ($probe)`"")

  Write-Host "Waiting for bridge (up to $TimeoutSec s)..."
  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 3
    if (Test-Path $script:GhReady) {
      Write-Host 'Bridge ready.' -ForegroundColor Green
      if (Test-Path $script:GhLog) { Get-Content $script:GhLog | ForEach-Object { Write-Host "  $_" } }
      return $true
    }
    if (-not (Get-Process Rhino -ErrorAction SilentlyContinue)) {
      if (Test-Path $script:GhLog) { Get-Content $script:GhLog | ForEach-Object { Write-Host "  $_" } }
      throw 'Rhino exited before the bridge came up.'
    }
  }
  if (Test-Path $script:GhLog) { Get-Content $script:GhLog | ForEach-Object { Write-Host "  $_" } }
  throw 'Bridge did not become ready.'
}

function Invoke-GhPy {
  param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Code,
    [int]$TimeoutSec = 900,
    [switch]$Raw
  )

  if (-not (Test-Path $script:GhReady)) { throw 'Bridge is not running. Call Start-GhBridge first.' }

  $id  = [Guid]::NewGuid().ToString('N').Substring(0, 12)
  $inp = Join-Path $script:GhIn  "$id.py"
  $out = Join-Path $script:GhOut "$id.json"

  # UTF8 without BOM: IronPython chokes on a BOM in an exec'd file.
  [System.IO.File]::WriteAllText($inp, $Code, (New-Object System.Text.UTF8Encoding $false))

  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  while ((Get-Date) -lt $deadline) {
    if (Test-Path $out) {
      Start-Sleep -Milliseconds 250
      $data = Get-Content $out -Raw | ConvertFrom-Json
      Remove-Item $out -Force -ErrorAction SilentlyContinue
      if ($Raw) { return $data }
      if (-not $data.ok) { throw "Snippet failed:`n$($data.error)" }
      return $data.result
    }
    if (-not (Get-Process Rhino -ErrorAction SilentlyContinue)) { throw 'Rhino exited while running the snippet.' }
    Start-Sleep -Milliseconds 400
  }
  throw "Snippet timed out after $TimeoutSec s."
}

function Get-GhCanvas {
  param(
    [Parameter(Mandatory = $true)][string]$Path,
    [int]$TimeoutSec = 120
  )
  $escaped = $Path.Replace('\', '\\')
  $code = "result = bridge.capture(r'$Path')"
  $saved = Invoke-GhPy $code -TimeoutSec $TimeoutSec
  if (-not (Test-Path $Path)) { throw "Capture reported success but no file at $Path" }
  Write-Host "Canvas -> $Path ($([math]::Round((Get-Item $Path).Length / 1KB)) KB)"
  return $saved
}

function Open-GhFile {
  param([Parameter(Mandatory = $true)][string]$GhFile, [int]$TimeoutSec = 300)
  if (-not (Test-Path $GhFile)) { throw "Definition not found: $GhFile" }
  return Invoke-GhPy "bridge.open(r'$GhFile')`nresult = {'name': bridge.document.DisplayName, 'objects': bridge.document.ObjectCount}" -TimeoutSec $TimeoutSec
}

function Invoke-GhSolveWait {
  # Grasshopper must be left alone to actually run the solution, so this kicks it
  # off and then polls with short snippets rather than blocking inside Rhino.
  param([int]$TimeoutSec = 1800, [switch]$Quiet)

  Invoke-GhPy 'result = bridge.begin_solve()' -TimeoutSec 120 | Out-Null
  $deadline = (Get-Date).AddSeconds($TimeoutSec)
  $last = ''
  while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 3
    $s = Invoke-GhPy 'result = bridge.settled()' -TimeoutSec 120
    if (-not $Quiet) {
      $now = ($s.busy -join ', ')
      if ($now -and $now -ne $last) { Write-Host "  busy: $now"; $last = $now }
    }
    if ($s.settled) { return $true }
  }
  return $false
}

function Build-AeroWorkflow {
  # Author a complete definition for one engine and save it, then open it.
  param(
    [ValidateSet('OpenFOAM', 'FluidX3D')][string]$Engine = 'OpenFOAM',
    [Parameter(Mandatory = $true)][string]$Path,
    [double]$Speed = 8.0,
    [int]$Iterations = 400,
    [int]$Cores = 4,
    [int]$CellsAcross = 10,
    [string]$Preset = 'fast'
  )

  $cfg = @{
    engine      = $Engine
    name        = [IO.Path]::GetFileNameWithoutExtension($Path)
    savePath    = $Path
    speed       = $Speed
    iterations  = $Iterations
    cores       = $Cores
    cellsAcross = $CellsAcross
    preset      = $Preset
    building    = @(20.0, 15.0, 12.0)
  }
  # No BOM: IronPython's json module treats one as garbage before the object.
  $cfgPath = Join-Path $script:GhRoot 'workflow.json'
  [IO.File]::WriteAllText($cfgPath, ($cfg | ConvertTo-Json),
    (New-Object System.Text.UTF8Encoding $false))

  $code = Get-Content (Join-Path $PSScriptRoot 'build_workflow.py') -Raw
  $r = Invoke-GhPy $code -TimeoutSec 300
  foreach ($n in $r.notes) { Write-Host "  note: $n" }
  if (-not $r.saved) { throw "Builder did not save to $Path" }
  Write-Host "Built $Engine workflow -> $Path" -ForegroundColor Green

  # The builder authors a fresh GH_Document and writes it to disk. Open it so the
  # live session (and canvas captures) show the same definition that was just saved,
  # not an empty editor.
  Open-GhFile -GhFile $Path | Out-Null
  return $r
}

function Get-GhReport {
  param([int]$TimeoutSec = 120)
  return Invoke-GhPy 'result = bridge.describe()' -TimeoutSec $TimeoutSec
}

function Show-GhReport {
  param($Report)
  if (-not $Report) { Write-Host 'No report.'; return }
  Write-Host ''
  Write-Host "Document: $($Report.document)   objects=$($Report.objectCount)"
  Write-Host ('=' * 78)
  foreach ($c in $Report.components) {
    $flag = if ($c.messages.error) { 'ERROR  ' } elseif ($c.messages.warning) { 'WARN   ' } else { '       ' }
    Write-Host "$flag$($c.name) [$($c.nickname)]  $($c.message)"
    foreach ($lvl in 'error', 'warning', 'remark') {
      foreach ($m in $c.messages.$lvl) { Write-Host "    ${lvl}: $m" }
    }
    foreach ($i in $c.inputs) {
      $wired = if ($i.sources -gt 0) { '<-' } else { '  ' }
      Write-Host "    in  $wired $($i.name) [$($i.nickname)]  $(($i.sample -join ' | '))"
    }
    foreach ($o in $c.outputs) {
      Write-Host "    out   $($o.name) = $($o.count)  $(($o.sample -join ' | '))"
    }
  }
  Write-Host ('=' * 78)
}
