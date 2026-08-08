# AeroGH Overnight Live Validation — TESTING LOG

**Branch:** `overnight/live-validation`  
**Started:** 2026-08-06  
**Sandbox:** `%LOCALAPPDATA%\AeroGH_TestBench\`

## Final summary

| Metric | Value |
| --- | --- |
| Suites run | 11 (W0 + W1–W10) |
| Tests passed | **76** |
| Tests failed | **0** (final verification) |
| Bugs found | 3 confirmed (+ 1 compile-gate harness issue) |
| Bugs fixed + committed | 4 commits (csproj exclude + 3 logic/doc fixes) |
| NEEDS-REVIEW / NEEDS-HUMAN | WSL install (needs elevated prompt) |
| Rhino crashes / forced restarts | 2 controlled restarts (install + Phase 7 verify) |
| Plan B used | No — real AeroGH.gha loaded |

### Final suite tally (Phase 7, fixed assembly)

| Suite | Result |
| --- | --- |
| W0_SelfTest | pass=3 fail=0 |
| W1_Domain | pass=12 fail=0 |
| W2_Boundary | pass=9 fail=0 |
| W3_Dictionary | pass=8 fail=0 |
| W4_SolverConfig | pass=9 fail=0 |
| W5_Residuals | pass=7 fail=0 |
| W6_FieldRead | pass=2 fail=0 |
| W7_VizMath | pass=10 fail=0 |
| W8_Climate | pass=4 fail=0 |
| W9_MockPipeline | pass=5 fail=0 |
| W10_PathTranslate | pass=7 fail=0 |

Rhino left alive; Remote Control responding; canvas = Remote Control + AeroGH Test Runner.

---

## Phase log

### Phase 0 — Setup
- Read `ScriptParasiteForDebugging\.cursorrules`
- `00_CustomRules\discoveries.md` created
- Sandbox dirs under `%LOCALAPPDATA%\AeroGH_TestBench\`
- Repo-local git identity: `AeroGH Overnight Agent` / `agent@localhost`
- Branch `overnight/live-validation`
- `*.rhl` gitignored; ScriptParasite folder committed

### Phase 1 — .NET SDK + compile gate
- Installed `Microsoft.DotNet.SDK.8` 8.0.423 via winget
- Compile gate: `dotnet build -f net7.0-windows` → GREEN
- Fixed csproj glob picking up ScriptParasite example

### Phase 2 — Load plugin
- Document backed up via GH_Archive
- AeroGH.gha → `%APPDATA%\Grasshopper\Libraries\`
- Restart: prefer `Start-Process` on the `.gh` file (file association)
- AeroGH loaded (53 proxies)

### Phase 3 — Test runner
- RhinoCode `CSharpComponent` with `RunScript(bool Run, string Suite, ref object Report)`
- `Tests/LiveBench/Set-Suite.ps1` + W0 self-test green

### Phase 4 — Fixtures
- Synthetic OF case, logs, tiny.epw
- Suites generated via `Build-Suites.ps1`

### Phase 5 — Suites W1–W10
- All suites executed; initial failures were test harness namespace/property mistakes, then fixed and re-run green

### Phase 6 — Fixes (committed)
1. `ResultsHelpers.TryResolveProvider` — stop gating field reads on `IsAvailable` (UI hang + false refusal)
2. `GeometryHelpers.FlowDirection` — correct XML docs + Unitize fallback to −Y
3. `DomainInspectorComponent.ComputeClearances` — measure wind-aligned clearances (was tautological with PaddingFactors)

### Phase 7 — Final verification
- Restarted Rhino, reinstalled fixed `.gha`, recreated runner, re-ran all suites → **76/76 pass**
- Saved `LiveBench.gh` under sandbox backups

### Phase 8 — WSL stretch
- `wsl --install -d Ubuntu --no-launch` **failed: requires elevation**
- Did **not** reboot (per safety contract)
- Rhino still alive after attempt
- **Remaining for human:**
  1. Open elevated PowerShell
  2. `wsl --install -d Ubuntu`
  3. Reboot if Windows requires it
  4. Inside Ubuntu: install OpenFOAM (`sudo apt update && sudo apt install -y openfoam`)
  5. From PowerShell only (never from a GH component), run a tiny `blockMesh` + short `simpleFoam` under `%LOCALAPPDATA%\AeroGH_TestBench\cases\` with a 10-minute kill timeout

---

## Bugs / findings

### Bug: Results gated on IsAvailable
**Fix commit:** `791458f`  
Results components called `provider.IsAvailable`, probing WSL on the UI thread and refusing valid case folders when OpenFOAM is absent.

### Bug: FlowDirection documentation / fallback
**Fix commit:** `33a3638`  
Docs said `0 = +Y`; implementation yields flow toward −Y. Fallback after failed Unitize now matches.

### Bug: Domain Inspector clearances tautological
**Fix commit:** `0982310`  
Clearances echoed `PaddingFactors`, so validation never warned. Now measured in the wind-aligned frame.

### Finding: WSL install needs elevation
Logged as NEEDS-HUMAN (Phase 8).

### Bug: Wind Domain Box buried under ground (post Phase 7)
**Date:** 2026-08-07  
**Symptom:** Domain brep sat entirely below Z=0 while input geometry sat on the ground plane.  
**Root cause:** `GeometryHelpers.BuildOrientedBox` used `new Plane(origin, lateral, flow)` → plane Z = −WorldZ, so height grew downward. Overnight W1 only checked `brep.IsValid`, not Z enclosure.  
**Fix:** Plane `(origin, flow, lateral)`; intervals X=flow / Y=lateral; `BoundsContain` + runtime Error on WindBox / DomainInspector when geometry is outside the domain. Live verify: domain Z `0..240`, geom Z `0..40`, enclosure true, 0 component errors.

### Milestone: first end-to-end workflow validated
**Date:** 2026-08-07
`ScriptParasiteForDebugging/03_Examples/TestCaseOne.gh` now solves start to finish —
domain, mesh (57 k cells), `foamRun -solver incompressibleFluid` for 1000 iterations,
and 897 probe values at pedestrian height — with zero errors. See `WORKFLOWS.md` for
what counts as a workflow and how to run one headlessly.

Validated with `.\Tests\LiveBench\Run-Workflow.ps1 -Reinstall` (~4.5 min).

### Bug: solves silently did nothing (`startFrom latestTime`)
**Date:** 2026-08-07
**Symptom:** Wind Simulation reported "Done" in seconds with 1000 iterations and no residuals.
**Root cause:** Stale time directories survived re-meshing and `controlDict` resumed from
`latestTime`, which already equalled `endTime`. The provider then reported
`run.MaxIterations` as the iteration count, disguising the no-op.
**Fix:** Always start from time 0; delete non-zero time directories before meshing (and
fail loudly if one is locked); throw when the solver prints no residual lines.

### Bug: Probe Points returned 897 identical values
**Date:** 2026-08-07
**Root cause:** Two failures stacked. Interpolated sampling never ran — OpenFOAM 11+ renamed
`postProcess` to `foamPostProcess`, the function-object file must be `system/sample`, and
sampledSet type `cloud` became `points`. The nearest-cell fallback then resolved every probe
to cell 0 because internal fields are parsed without coordinates.
**Fix:** Corrected the sample dictionary and output path; back the fallback with real cell
centres from `-func writeCellCentres`; warn whenever a value came from a nearest cell rather
than interpolation.

### Bug: "Diverged" reported for a run that was merely unconverged
**Date:** 2026-08-07
**Root cause:** `EvaluateVerdict` called anything above `criterion * 1e3` diverged.
**Fix:** Divergence now means residuals grew (latest > 100× the best seen) or went non-finite.
Status text carries the actual residual, the criterion and the iteration count.

### Change: unwired inputs are no longer errors
**Date:** 2026-08-07
Every AeroGH input is `Optional` to Grasshopper; `RequireInput` labels the capsule
`needs <input>` in grey. Errors are reserved for data that arrived and could not be used.
Verified across all 53 AeroGH objects with `Tests/LiveBench/gh_unwired_check.py`: 0 offenders.

### Bug: the inflow was applied to a side wall, so no air entered the domain
**Date:** 2026-08-08
**Root cause:** blockMesh writes the domain in its own frame, so `xMin`/`xMax` are the ends
of the tunnel and `yMin`/`yMax` its side walls. `BuildPatchMap` re-derived the inlet from
world axes because `WindSimulationComponent` passed `CaseSetup.Domain = null`, so for a north
wind it chose `yMax` — a 42x12 side wall — and set `fixedValue (0 -11 0)` there. A velocity
parallel to its own patch carries zero flux, which OpenFOAM accepts without complaint. The
solver ran its full 1000 iterations on still air and reported "Converging".
**Fix:** `MeshHandle` carries the `AeroDomain`; the solve passes it into `CaseSetup`.
`EnsureFlowDeveloped` now fails the solve when the fastest cell is under 5 % of the inlet
speed. New LiveBench case `W3_Dictionary/oriented_inlet_is_tunnel_end` pins the mapping.
**Verified:** inlet `xMin` area 264 m² with flux −2904 m³/s against outlet +2904 (0.01 %
imbalance); interior velocities 0.15–14.3 m/s, mean 9.8, with 4214 cells sheltered below
3 m/s and 1244 accelerated past 12 m/s around the corners.

### Bug: snappyHexMesh kept the inside of the building
**Date:** 2026-08-08
**Root cause:** `locationInMesh` was placed a quarter of the way along the flow axis, which
with guideline clearances (5H upstream, 15H downstream) falls inside the geometry. The
resulting mesh had a single patch, `geometry`, and no tunnel walls. Auto Mesh still called it
valid at 49,680 cells because `ParseCellCount` read the combined log, which opens with
blockMesh's background grid.
**Fix:** Seed halfway along the upstream clearance; prefer checkMesh's cell count; throw when
any of the six tunnel patches is missing from `constant/polyMesh/boundary` after meshing.

### Change: accuracy and speed are now dials rather than guesses
**Date:** 2026-08-08
Auto Mesh exposes Cells Across Building, Surface Refinement and Boundary Layers and reports
the estimated background cell count. Wind Simulation exposes Iterations, Convergence, Cores,
Scheme and Turbulence, and relaxation factors follow the scheme preset. Solves run in
parallel through `decomposePar` + `mpirun` + `reconstructPar`. TestCaseOne went from roughly
four minutes to about 90 seconds on four cores.

---

## How to resume the harness

1. Ensure Rhino + Grasshopper open with Remote Control on canvas (or open `%LOCALAPPDATA%\AeroGH_TestBench\backups\LiveBench.gh`)
2. Runner guid is stored in `%LOCALAPPDATA%\AeroGH_TestBench\runner_guid.txt` (recreate via Section 14 if missing)
3. `.\Tests\LiveBench\Set-Suite.ps1 -SuiteName W1_Domain -RunnerGuid <guid>`
