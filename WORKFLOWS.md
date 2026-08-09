# Example workflows

## What "a workflow" means here

A workflow is **one Grasshopper file that runs end to end and demonstrates a
capability of AeroGH**. Not a screenshot, not a list of components to place, not a
unit test of a helper method. Someone opens the file, hits solve, and gets a result
they could show a client.

A workflow must:

1. Start from geometry that the file itself creates. No Rhino document dependency,
   no "pick a Brep".
2. Run every stage of the pipeline it claims to demonstrate — domain, boundary
   conditions, mesh, solve, and at least one result read.
3. Finish with numbers or geometry a person can look at.
4. Solve with **zero errors and zero warnings** on a clean machine, or, where a
   warning is genuinely correct, only that warning.
5. Be small enough to solve in a few minutes.

If a definition stops halfway because a component is unimplemented, it is not a
workflow yet. If it produces output but the numbers are the same everywhere, it is
not a workflow either — that is usually a sampling bug wearing a result's clothes.

## Reference definitions (both engines)

| File | Engine | What it proves |
|------|--------|----------------|
| `Tests/LiveBench/workflows/W_OpenFOAM.gh` | OpenFOAM | Domain → AutoMesh → Wind → Probe / Section / Legend |
| `Tests/LiveBench/workflows/W_FluidX3D.gh` | FluidX3D | Same graph with Engine=FluidX3D, lattice velocity + duration |

Rebuild and solve through the live bridge (required by
`.cursor/rules/verify-in-grasshopper.mdc`):

```powershell
. .\Tests\LiveBench\Gh-Bridge.ps1
Start-GhBridge -Reinstall
Build-AeroWorkflow -Engine OpenFOAM -Path .\Tests\LiveBench\workflows\W_OpenFOAM.gh
Invoke-GhSolveWait -TimeoutSec 900
Show-GhReport (Get-GhReport)
Get-GhCanvas -Path $env:LOCALAPPDATA\AeroGH_TestBench\results\shot.png

Build-AeroWorkflow -Engine FluidX3D -Path .\Tests\LiveBench\workflows\W_FluidX3D.gh -CellsAcross 6
Invoke-GhSolveWait -TimeoutSec 2400   # first compile is slow; later runs hit the cache
```

Point Install Engines at your FluidX3D checkout once before that path will mesh.

## Running one headlessly

`Tests/LiveBench/Run-Workflow.ps1` launches a fresh Rhino, solves a definition
without ever showing the Grasshopper editor, and prints what every component did:
its runtime messages, what each input received, and a sample of each output.
Prefer `Gh-Bridge.ps1` when you also need a canvas screenshot.

```powershell
# Solve the default example and report every component
.\Tests\LiveBench\Run-Workflow.ps1

# Rebuild-then-test loop
dotnet build AeroGH.csproj -c Debug
.\Tests\LiveBench\Run-Workflow.ps1 -Reinstall

# Inspect the wiring of a definition without paying for a solve
.\Tests\LiveBench\Run-Workflow.ps1 -NoSolve

# A different file
.\Tests\LiveBench\Run-Workflow.ps1 -GhFile C:\path\to\Other.gh
```

The probe (`gh_workflow_probe.py`) loads Grasshopper as a plug-in and adds the
document straight to the document server. Because the editor never opens, the
"Getting started with Grasshopper" splash and other canvas dialogs cannot stall the
run. Async AeroGH components still deliver: they re-expire through
`GH_Document.NewSolution`, which does not need a canvas.

Progress is streamed to `%LOCALAPPDATA%\AeroGH_TestBench\results\workflow_probe.log`
and the full report lands next to it as `workflow_probe.json`.

## Checking that unwired components stay quiet

An unfinished definition is not a mistake. Every AeroGH input is `Optional` to
Grasshopper, and `AeroComponentBase.RequireInput` labels the capsule grey with
`needs <input>` instead of turning it red. An error is reserved for data that
arrived and could not be used.

`Tests/LiveBench/gh_unwired_check.py` places every AeroGH component on a blank
canvas with nothing connected and solves:

```powershell
Start-Process 'C:\Program Files\Rhino 8\System\Rhino.exe' `
  -ArgumentList @('/nosplash', '/runscript="_-RunPythonScript (C:\Users\jmoser\source\Arow\Tests\LiveBench\gh_unwired_check.py)"')
# then read %LOCALAPPDATA%\AeroGH_TestBench\results\unwired_check.json
```

`offenders` must be empty.

## The current example: TestCaseOne

`ScriptParasiteForDebugging/03_Examples/TestCaseOne.gh` — pedestrian-level wind
around an isolated building.

| Stage | Component | What it does |
| --- | --- | --- |
| Geometry | `Orthotope` | A 2 m cube at the origin, the building |
| Domain | Wind Domain (Box) | Wind-aligned box, 1.5 % blockage |
| Inflow | Uniform Inflow | 11 m/s |
| Mesh | Auto Mesh | blockMesh + snappyHexMesh, ~63 k cells |
| Solve | Wind Simulation | `foamRun -solver incompressibleFluid`, 1000 iterations on 4 cores |
| Read | Probe Points | 989 points on a 1.75 m grid over the ground plane |

Solver Settings carries the engine, the study, and the fluid — kinematic viscosity and
density are inputs now rather than constants inside the OpenFOAM writer, because a lattice
engine derives its entire unit system from them. Run Settings carries the compute budget
plus the two dials a transient engine needs: physical duration and the washout fraction
before averaging opens. Both are `Optional` and default to what the definition did before.

The probe grid is built by deconstructing the domain Brep, taking **face 4** (the
ground plane), dividing it, and offsetting it up by the pedestrian height. Face 5
is the domain ceiling; probing that puts every point outside the mesh and the
component will say so.

Expected result: 989 velocities that vary across the grid, roughly free-stream
(11 m/s) upwind of the cube and disturbed in its wake, and a status line reading
`Still converging after 1000 iterations: worst residual …`. One warning is correct
and expected — the outermost ring of grid points sits on the domain faces, beyond
the outermost cell centres, so those values are copied from the closest cell.

Runtime: about 90 seconds, most of it in the solver.

## Checking that a solve is physically real

Residuals falling is not evidence that anything happened. A solve can run its full
iteration count, print a tidy convergence trend and leave the air completely still
if the inflow lands on the wrong boundary patch. Two commands settle it, both run
through `Tests/LiveBench/foam.bat` (which sources the blueCFD environment):

```powershell
$c = "$env:LOCALAPPDATA\..\Local\Temp\AeroGH\autoMesh"
.\Tests\LiveBench\foam.bat $c foamPostProcess -func '"patchFlowRate(patch=xMin)"' -latestTime
.\Tests\LiveBench\foam.bat $c foamPostProcess -func '"patchFlowRate(patch=xMax)"' -latestTime
```

For TestCaseOne the inlet is `xMin`, its area is 264 m² (22 m wide × 12 m tall) and
the flux is −2904 m³/s, which is exactly 264 × 11. The outlet flux must match to
within a fraction of a percent. An inlet area of 504 m² means the patch map picked
a side wall; a flux of zero means the prescribed velocity is tangential to its own
patch and no air is entering.

Note that the patch names are **frame-local**: `xMin` and `xMax` are always the two
ends of the wind tunnel and `yMin`/`yMax` always its side walls, however the domain
is rotated in the world.

## Running the same definition on FluidX3D

Set Solver Settings' `Engine` to `FluidX3D`. Nothing else in the definition changes: the
domain, the boundary conditions and the probe grid are stated neutrally and the provider
decides how to realize them. What you get back is different, and deliberately so.

**Before it runs.** Install Engines has to have been pointed at a FluidX3D source tree, an
OpenCL runtime and a C++ toolchain — the engine is compiled per case, not installed as a
binary. Auto Mesh does not mesh; it commits a lattice and reports its dimensions and memory.
Expect capability notes on every solve: FluidX3D has only no-slip bounce-back, so a
roughness length is dropped, refinement regions are ignored, and the result is tagged
`FidelityTier.Preview`.

**What the dials do.** There is no iteration count. A lattice run is a length of physical
time, and once the cell size is chosen the time step follows from it — halving the cell
multiplies the cells by eight *and* doubles the steps, so resolution costs time twice over.
Three inputs matter:

| Input | Where | Effect |
| --- | --- | --- |
| `Physical Duration` | Run Settings | Seconds to simulate. Empty means six flow-through times. |
| `Washout Fraction` | Run Settings | How much of the run to discard before averaging. Below 0.3 the mean still carries the start-up transient. |
| `Target Lattice Velocity` | Run Settings | Accuracy against cost. 0.05 is the usual compromise; above 0.1 compressibility error becomes visible. |
| `memoryBudgetGb` | Advanced Settings, schema `fluidx3d` | Caps the lattice. The planner coarsens the cell size until it fits and says by how much. |

**Reading the result.** A steady answer from a transient engine is a time mean over the
post-washout window, and the field reports itself as such. If only one snapshot fell inside
the window the component warns rather than presenting a single instant as a mean — an LES
snapshot of an urban wake is not a wind speed anyone should quote.

**Checking it is physically real.** The equivalent of the flux check above is the
stationarity metric in the run log: the generated setup logs a bulk velocity magnitude at
every snapshot, and it should stop drifting well before the averaging window opens. A metric
still climbing at washout means the duration is too short and the mean is being taken over
a flow that has not developed.
