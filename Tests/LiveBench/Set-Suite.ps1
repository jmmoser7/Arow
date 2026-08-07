<#
.SYNOPSIS
  Copy a LiveBench suite into the runner file, load it into GH, set inputs, solve.
#>
param(
  [Parameter(Mandatory = $true)]
  [string]$SuiteName,

  [string]$RepoRoot = '',

  [string]$RunnerGuid = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
  $here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
  $RepoRoot = (Resolve-Path (Join-Path $here '..\..')).Path
}

function CA([string]$s) {
  'new string(new char[]{' + (($s.ToCharArray() | ForEach-Object { '(char)' + [int]$_ }) -join ',') + '})'
}

function GuidCtor([string]$guidText) {
  $g = [Guid]::Parse($guidText)
  $ba = $g.ToByteArray()
  $a = [BitConverter]::ToInt32($ba, 0)
  $b = [BitConverter]::ToInt16($ba, 4)
  $c = [BitConverter]::ToInt16($ba, 6)
  $tail = ($ba[8..15] | ForEach-Object { "$_" }) -join ', '
  return "new System.Guid($a, unchecked((short)$b), unchecked((short)$c), $tail)"
}

function Invoke-GhEval([string]$code) {
  $flat = ($code -split "`r?`n" | ForEach-Object { $_.Trim() }) -join ' '
  if ($flat.Contains([char]34) -or $flat.Contains([char]92)) {
    throw 'Eval code must not contain double quotes or backslashes. Use CA() for strings.'
  }
  $body = '{"code": "' + $flat + '"}'
  return Invoke-RestMethod -Uri 'http://localhost:8765/eval' -Method Post -Body $body -ContentType 'application/json' -TimeoutSec 120
}

$suitePath = Join-Path $RepoRoot "Tests\LiveBench\suites\$SuiteName.cs"
$targetPath = Join-Path $RepoRoot 'ScriptParasiteForDebugging\01_Scripts\AeroGH_TestRunner.cs'
if (-not (Test-Path $suitePath)) { throw "Suite not found: $suitePath" }

Copy-Item -Path $suitePath -Destination $targetPath -Force
Write-Host "Copied $SuiteName -> $targetPath"

if ([string]::IsNullOrWhiteSpace($RunnerGuid)) {
  $comps = curl.exe -s --max-time 10 http://localhost:8765/components | ConvertFrom-Json
  $runner = $comps.components | Where-Object { $_.name -eq 'AeroGH Test Runner' -or $_.nickname -eq 'AGHTest' } | Select-Object -First 1
  if (-not $runner) {
    $runner = $comps.components | Where-Object { $_.isScriptComponent -eq $true } | Select-Object -First 1
  }
  if (-not $runner) { throw 'Could not find AeroGH Test Runner component on canvas' }
  $RunnerGuid = [string]$runner.guid
}

Write-Host "Runner guid: $RunnerGuid"
$gexpr = GuidCtor $RunnerGuid
$fwd = $targetPath.Replace('\', '/')

$code = @(
  "var obj = doc.FindObject($gexpr, true);"
  'if (obj == null) return ' + (CA 'NO_OBJ') + ';'
  'var comp = (Grasshopper.Kernel.IGH_Component)obj;'
  'var txt = System.IO.File.ReadAllText(' + (CA $fwd) + ');'
  'System.Type iface = null;'
  'foreach (var it in obj.GetType().GetInterfaces()) { if (it.Name == ' + (CA 'IScriptComponent') + ') { iface = it; break; } }'
  'if (iface == null) return ' + (CA 'NO_IFACE') + ';'
  'iface.GetProperty(' + (CA 'Text') + ').SetValue(obj, txt, null);'
  'comp.ExpireSolution(true);'
  'return ' + (CA 'LOADED') + ';'
) -join ' '

$resp = Invoke-GhEval $code
Write-Host ($resp | ConvertTo-Json -Depth 6)

$codeSet = @(
  "var obj = doc.FindObject($gexpr, true);"
  'var comp = (Grasshopper.Kernel.IGH_Component)obj;'
  'var pRun = comp.Params.Input[0];'
  'var pSuite = comp.Params.Input[1];'
  'var pdRun = pRun.GetType().GetProperty(' + (CA 'PersistentData') + ').GetValue(pRun, null);'
  'pdRun.GetType().GetMethod(' + (CA 'Clear') + ', System.Type.EmptyTypes).Invoke(pdRun, null);'
  'object[] runArgs = new object[]{ new Grasshopper.Kernel.Types.GH_Boolean(true) };'
  'pdRun.GetType().GetMethod(' + (CA 'Append') + ', new System.Type[]{ typeof(Grasshopper.Kernel.Types.IGH_Goo) }).Invoke(pdRun, runArgs);'
  'var pdSuite = pSuite.GetType().GetProperty(' + (CA 'PersistentData') + ').GetValue(pSuite, null);'
  'pdSuite.GetType().GetMethod(' + (CA 'Clear') + ', System.Type.EmptyTypes).Invoke(pdSuite, null);'
  'object[] suiteArgs = new object[]{ new Grasshopper.Kernel.Types.GH_String(' + (CA $SuiteName) + ') };'
  'pdSuite.GetType().GetMethod(' + (CA 'Append') + ', new System.Type[]{ typeof(Grasshopper.Kernel.Types.IGH_Goo) }).Invoke(pdSuite, suiteArgs);'
  'pRun.ExpireSolution(false);'
  'pSuite.ExpireSolution(false);'
  'comp.ExpireSolution(true);'
  'return ' + (CA 'INPUTS_SET') + ';'
) -join ' '

$resp2 = Invoke-GhEval $codeSet
Write-Host ($resp2 | ConvertTo-Json -Depth 6)

Invoke-RestMethod -Uri 'http://localhost:8765/solve' -Method Post -TimeoutSec 120 | Out-Null
Start-Sleep -Seconds 3

$detail = curl.exe -s --max-time 10 "http://localhost:8765/component/$RunnerGuid"
Write-Host $detail
$out = curl.exe -s --max-time 10 "http://localhost:8765/component/$RunnerGuid/output/0"
Write-Host $out

$jsonPath = Join-Path $env:LOCALAPPDATA "AeroGH_TestBench\results\$SuiteName.json"
if (Test-Path $jsonPath) {
  Write-Host "RESULTS:"
  Get-Content $jsonPath -Raw
} else {
  Write-Warning "No results JSON at $jsonPath"
}
