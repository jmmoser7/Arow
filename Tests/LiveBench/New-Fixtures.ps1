# Creates synthetic fixtures under %LOCALAPPDATA%\AeroGH_TestBench\fixtures
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'AeroGH_TestBench\fixtures'
$cases = Join-Path $env:LOCALAPPDATA 'AeroGH_TestBench\cases'
New-Item -ItemType Directory -Force -Path $root, $cases | Out-Null

# --- Synthetic OpenFOAM case (tiny) ---
$case = Join-Path $root 'synthetic_case'
@('0','constant','system','0.5','1') | ForEach-Object {
  New-Item -ItemType Directory -Force -Path (Join-Path $case $_) | Out-Null
}

$foamHeader = @'
FoamFile
{
    version     2.0;
    format      ascii;
    class       volVectorField;
    object      U;
}
'@

# Tiny U field: 8 cell centers as nonuniform list (simplified internalField)
$uField = @"
$foamHeader

dimensions      [0 1 -1 0 0 0 0];

internalField   nonuniform List<vector>
8
(
(1 0 0)
(1 0 0)
(1 0 0)
(1 0 0)
(1.1 0.1 0)
(1.1 0.1 0)
(0.9 -0.1 0)
(0.9 -0.1 0)
)
;

boundaryField
{
}
"@
Set-Content -Path (Join-Path $case '0\U') -Value $uField -Encoding ASCII
Set-Content -Path (Join-Path $case '0.5\U') -Value $uField -Encoding ASCII
Set-Content -Path (Join-Path $case '1\U') -Value $uField -Encoding ASCII

$pHeader = $foamHeader -replace 'volVectorField','volScalarField' -replace 'object\s+U','object      p'
$pField = @"
$pHeader

dimensions      [0 2 -2 0 0 0 0];

internalField   nonuniform List<scalar>
8
(
0
0.1
0.2
0.1
0
-0.1
-0.2
-0.1
)
;

boundaryField
{
}
"@
Set-Content -Path (Join-Path $case '0\p') -Value $pField -Encoding ASCII
Set-Content -Path (Join-Path $case '1\p') -Value $pField -Encoding ASCII

$control = @'
FoamFile
{
    version     2.0;
    format      ascii;
    class       dictionary;
    object      controlDict;
}

application     simpleFoam;
startFrom       startTime;
startTime       0;
stopAt          endTime;
endTime         10;
deltaT          1;
writeControl    timeStep;
writeInterval   1;
'@
Set-Content -Path (Join-Path $case 'system\controlDict') -Value $control -Encoding ASCII

# polyMesh marker so PopulateCaseTimes has something
New-Item -ItemType Directory -Force -Path (Join-Path $case 'constant\polyMesh') | Out-Null
Set-Content -Path (Join-Path $case 'constant\polyMesh\points') -Value "/* synthetic */" -Encoding ASCII

# --- Solver logs ---
$logs = Join-Path $root 'logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null

$convLog = @'
Time = 1
smoothSolver:  Solving for Ux, Initial residual = 0.05, Final residual = 0.001, No Iterations 5
smoothSolver:  Solving for Uy, Initial residual = 0.04, Final residual = 0.001, No Iterations 5
smoothSolver:  Solving for Uz, Initial residual = 0.03, Final residual = 0.001, No Iterations 5
GAMG:  Solving for p, Initial residual = 0.02, Final residual = 1e-6, No Iterations 8
Time = 2
smoothSolver:  Solving for Ux, Initial residual = 0.005, Final residual = 1e-5, No Iterations 3
smoothSolver:  Solving for Uy, Initial residual = 0.004, Final residual = 1e-5, No Iterations 3
smoothSolver:  Solving for Uz, Initial residual = 0.003, Final residual = 1e-5, No Iterations 3
GAMG:  Solving for p, Initial residual = 0.002, Final residual = 1e-7, No Iterations 4
Time = 3
smoothSolver:  Solving for Ux, Initial residual = 5e-5, Final residual = 1e-8, No Iterations 2
smoothSolver:  Solving for Uy, Initial residual = 4e-5, Final residual = 1e-8, No Iterations 2
smoothSolver:  Solving for Uz, Initial residual = 3e-5, Final residual = 1e-8, No Iterations 2
GAMG:  Solving for p, Initial residual = 2e-5, Final residual = 1e-9, No Iterations 2
'@
Set-Content -Path (Join-Path $logs 'converging.log') -Value $convLog -Encoding ASCII

$divLog = @'
Time = 1
smoothSolver:  Solving for Ux, Initial residual = 0.1, Final residual = 0.05, No Iterations 20
Time = 2
smoothSolver:  Solving for Ux, Initial residual = 10, Final residual = 5, No Iterations 20
Time = 3
smoothSolver:  Solving for Ux, Initial residual = 1e20, Final residual = nan, No Iterations 20
Floating point exception
'@
Set-Content -Path (Join-Path $logs 'diverged.log') -Value $divLog -Encoding ASCII

$meshLog = @'
Mesh Information
Mesh with 12345 cells and 40000 faces
nCells: 12345
Finished meshing with 12345 cells
'@
Set-Content -Path (Join-Path $logs 'mesh.log') -Value $meshLog -Encoding ASCII

$failLog = @'
--> FOAM FATAL ERROR
snappyHexMesh failed: cannot project edge
cannot find file "points" in constant/polyMesh
'@
Set-Content -Path (Join-Path $logs 'snappy_fail.log') -Value $failLog -Encoding ASCII

# --- Minimal EPW ---
$epw = Join-Path $root 'tiny.epw'
$epwLines = New-Object System.Collections.Generic.List[string]
# 8 header lines
1..8 | ForEach-Object { $epwLines.Add("HEADER$_,,,,,,,,,,,,,,,,,,,,") } | Out-Null
# Data rows: need >=22 CSV columns; cols 20=dir, 21=speed (0-based would be index 20)
# Build 24 hours: dirs 0,90,180,270 cycling, speed 5 except one calm
for ($h = 0; $h -lt 24; $h++) {
  $dir = ($h % 4) * 90
  $spd = if ($h -eq 0) { 0 } else { 5 }
  $cols = @()
  for ($i = 0; $i -lt 22; $i++) {
    if ($i -eq 20) { $cols += "$dir" }
    elseif ($i -eq 21) { $cols += "$spd" }
    else { $cols += '0' }
  }
  $epwLines.Add(($cols -join ','))
}
Set-Content -Path $epw -Value $epwLines -Encoding ASCII

# Marker file
@{
  created = (Get-Date).ToString('o')
  case = $case
  epw = $epw
  logs = $logs
} | ConvertTo-Json | Set-Content (Join-Path $root 'manifest.json')

Write-Host "Fixtures ready under $root"
Get-ChildItem -Recurse $root | Select-Object FullName, Length | Format-Table -AutoSize
