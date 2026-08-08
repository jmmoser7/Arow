# Shared helpers for driving the ScriptParasite Remote Control /eval endpoint.
# Dot-source this file:  . .\Tests\LiveBench\Gh-Eval.ps1
#
# The remote /eval JSON parser is naive: the posted C# must contain no double
# quotes and no backslashes. Use CA() to build string literals as char arrays
# and GuidCtor() to build System.Guid literals numerically.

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

function Invoke-GhEval([string]$code, [int]$TimeoutSec = 180) {
  $flat = ($code -split "`r?`n" | ForEach-Object { $_.Trim() }) -join ' '
  if ($flat.Contains([char]34) -or $flat.Contains([char]92)) {
    throw 'Eval code must not contain double quotes or backslashes. Use CA() for strings.'
  }
  $resp = Invoke-RestMethod -Uri 'http://localhost:8765/eval' -Method Post `
    -Body ('{"code": "' + $flat + '"}') -ContentType 'application/json' -TimeoutSec $TimeoutSec
  if ($resp.error) { throw ($resp | ConvertTo-Json -Depth 6) }
  return $resp.result
}

function Get-GhComponents {
  Invoke-RestMethod -Uri 'http://localhost:8765/components' -TimeoutSec 20
}

function Invoke-GhSolve {
  Invoke-RestMethod -Uri 'http://localhost:8765/solve' -Method Post -TimeoutSec 600
}
