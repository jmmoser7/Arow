# Discoveries — AeroGH Overnight Live Validation

Read this BEFORE starting work. Append new discoveries immediately.

## Discovery: Overnight campaign sandbox layout
**Date:** 2026-08-06
**Problem:** Need a confined write root so autonomous agents cannot destroy Rhino/user files.
**Root Cause:** CFD and test harnesses write freely by default.
**Solution:** All agent disk I/O goes under `%LOCALAPPDATA%\AeroGH_TestBench\` with `cases\`, `fixtures\`, `results\`, `logs\`, `backups\`. Assert absolute path prefix before any write/delete.
**Rule:** Never `Remove-Item -Recurse` outside the sandbox root.

## Discovery: GH document backup via GH_Archive
**Date:** 2026-08-06
**Problem:** doc.Write(string) and GH_DocumentIO.Write do not exist / wrong signature.
**Root Cause:** GH_Document.Write expects GH_IWriter; GH_DocumentIO has no Write(string).
**Solution:** Use GH_Archive: CreateTopLevelNode returns GH_IWriter; doc.Write(root); archive.WriteToFile(path, true, false).
**Rule:** Prefer GH_Archive for autonomous GH document backups. Always write under sandbox.

## Discovery: Reliable Rhino+GH restart for Remote Control
**Date:** 2026-08-06
**Problem:** /runscript and RunPythonScript failed to reopen TestCaseOne.gh with Remote Control after Rhino kill.
**Root Cause:** Command-line Grasshopper open scripts are brittle; .gh file association works.
**Solution:** Stop-Process Rhino, then Start-Process the .gh path so Windows launches Rhino8.Grasshopper.Document association. Poll GET /status up to 3 minutes.
**Rule:** Prefer shell-executing the .gh file over /runscript for unsupervised restarts. Never reboot the machine.

## Discovery: Prefer Start-Process on .gh for Rhino restart
**Date:** 2026-08-06
**Problem:** /runscript and RunPythonScript failed to restore Remote Control after Rhino kill.
**Root Cause:** Grasshopper open scripts are brittle on Rhino 8.24.
**Solution:** Stop-Process Rhino; Start-Process the .gh path (Rhino8.Grasshopper.Document association); poll GET /status.
**Rule:** Never reboot the machine overnight. Save LiveBench.gh with runner to sandbox backups after setup.

## Discovery: Enums live in AeroGH.Core not Core.Model
**Date:** 2026-08-06
**Problem:** Reflection type lookups for StudyType/SolverEngine/CaseSetup failed.
**Root Cause:** Enums and CaseSetup are in namespace AeroGH.Core; CaseHandle.Directory (not CaseDirectory); Times (not AvailableTimes); BoundaryConditions is get-only.
**Solution:** Use correct type names/properties; never SetValue get-only list props � mutate the existing list.
**Rule:** Probe types via AppDomain before writing suites.

## Discovery: Results must not call IsAvailable
**Date:** 2026-08-06
**Problem:** TryResolveProvider blocked field reads when OpenFOAM absent / WSL missing.
**Root Cause:** IsAvailable probes WSL on UI thread.
**Solution:** Resolve provider from registry only for ReadField paths.
**Rule:** Never call IsAvailable/TryDetect/Mesh/Solve from LiveBench suites or results helpers.

## Discovery: BuildOrientedBox plane handedness buried domains under ground
**Date:** 2026-08-07
**Problem:** Wind Domain (Box) placed the domain entirely below Z=0 while buildings sat on the ground plane.
**Root Cause:** `new Plane(origin, lateral, flow)` makes Z = lateral x flow = -WorldZ when lateral = WorldZ x flow. Box height then grew downward.
**Solution:** Use `new Plane(origin, flow, lateral)` so Z = flow x lateral = +WorldZ; map intervals as X=flow length, Y=lateral width. Added BoundsContain + AppendEnclosureWarning; WindBox/DomainInspector raise Error if geometry is not enclosed.
**Rule:** Any oriented CFD box must assert plane.ZAxis.Z > 0 (or BoundsContain geometry) in LiveBench; validity alone is insufficient.

## Discovery: Grasshopper solves headlessly; the editor is the unreliable part
**Date:** 2026-08-07
**Problem:** Driving the canvas through `/runscript "_-Grasshopper _Document _Open ..."` stalled on the "Getting started with Grasshopper" splash, and SendKeys/COM automation was worse.
**Root Cause:** Anything that needs the editor window inherits its modal dialogs. `_-Grasshopper` also swallowed the rest of the runscript command chain.
**Solution:** `Rhino.PlugIns.PlugIn.LoadPlugIn(<GH guid>)`, then `GH_DocumentIO().Open(path)` + `Instances.DocumentServer.AddDocument(doc)` + `doc.NewSolution(True)`. No canvas, no dialogs. Async components still deliver because `ExpireSolution(true)` calls `GH_Document.NewSolution` directly, and `RhinoApp.Wait()` in a loop pumps the UI thread their callbacks marshal onto.
**Rule:** Validate workflows with `Tests/LiveBench/Run-Workflow.ps1`. Never automate the Grasshopper canvas. `AddDocument`'s second parameter is by-ref in this build, so call the single-argument overload from IronPython.

## Discovery: `startFrom latestTime` made solves silently do nothing
**Date:** 2026-08-07
**Problem:** Wind Simulation reported "Done" with 1000 iterations and 11 time directories in seconds, and residuals were empty.
**Root Cause:** `UpdateControlDictForSolve` wrote `startFrom latestTime`, and `Mesh()` left the previous run's time directories in place. latestTime == endTime, so `foamRun` exited immediately. The provider then backfilled `iteration = run.MaxIterations`, which made the no-op look like a completed run.
**Solution:** Always `startFrom startTime` (AeroGH has no continue-a-run operation), delete every non-zero time directory before meshing, and throw when the solver prints no residual lines at all.
**Rule:** Never substitute a requested value for a measured one. If nothing was measured, say so.

## Discovery: internal fields have no coordinates, so nearest-cell sampling collapsed
**Date:** 2026-08-07
**Problem:** Probe Points returned 897 identical values that looked like a plausible result.
**Root Cause:** `TryParseNonUniformList` filled `Points` with `Point3d.Origin`, so `NearestIndex` returned cell 0 for every probe. The interpolated path had failed silently first: `postProcess` is `foamPostProcess` in OpenFOAM 11+, the function-object file must be named `system/sample` (not `sampleDict`), sampledSet type `cloud` was removed in favour of `points`, `libs ("libsampling.so")` is required, and output goes to `postProcessing/sample/<time>/probes.xy`.
**Solution:** Fixed the sample dict, and back the fallback with real cell centres from `-func writeCellCentres` (the `C` volVectorField). Warn whenever values came from a nearest cell rather than interpolation.
**Rule:** A field read that returns the same number N times is a bug, not a result. Assert variance in LiveBench.

## Discovery: OpenFOAM list terminators are `)` newline `;`
**Date:** 2026-08-07
**Problem:** Large `nonuniform List<vector>` bodies failed to parse.
**Root Cause:** The parser searched for the literal `");"`, but OpenFOAM writes the closing parenthesis and the semicolon on separate lines.
**Solution:** Scan for the matching parenthesis by depth (`FindListEnd`).
**Rule:** Never pattern-match OpenFOAM punctuation across a line break.

## Discovery: patch names follow the domain frame, not the world axes
**Date:** 2026-08-08
**Problem:** A 1000-iteration solve finished in seconds and reported "Converging". Every probe read about 0.011 m/s against an 11 m/s inlet, and the interior mean velocity was 0.034 m/s: the air never moved.
**Root Cause:** `blockMesh` writes the box in the domain's own frame, whose X axis is the flow, so `xMin`/`xMax` are the ends of the tunnel and `yMin`/`yMax` are its side walls whatever the compass direction. `BuildPatchMap` re-derived the inlet from world axes because `WindSimulationComponent` set `CaseSetup.Domain = null` and the frame was therefore invisible to it. For a north wind it picked `yMax`, a 42x12 side wall, and applied `fixedValue (0 -11 0)` there. That velocity is tangential to its own patch, so the flux through it is exactly zero and OpenFOAM reports no error at all.
**Solution:** `MeshHandle` now carries the `AeroDomain` it was built from and the solve passes it into `CaseSetup`, so the patch map sees the frame. `EnsureFlowDeveloped` fails the solve when the fastest cell is under 5% of the inlet speed.
**Rule:** Verify a solve with physics, not with residuals. Check the inlet patch area against the domain face it should be (here 22x12 = 264, not 42x12 = 504) and check that the inlet and outlet fluxes balance: `foamPostProcess -func "patchFlowRate(patch=xMin)"`.

## Discovery: a saved .gh never gains inputs added later, and 62% of inputs were hidden
**Date:** 2026-08-08
**Problem:** Components appeared to have almost no inputs. `Wind Simulation` showed only Mesh and Boundaries out of ten declared; `Wind Domain (Box)` showed one of twelve. Worse, `Wind Direction` is declared `InputTier.Primary` and appears on a freshly placed component, but was absent from the same component loaded from `TestCaseOne.gh`.
**Root Cause:** Two independent defects. (1) 102 of 165 declared inputs were `InputTier.Optional`, and `IsVisible` hid every optional input until it was individually ticked in a right-click submenu, so the default component was nearly bare. (2) `AeroComponentBase.Read` reconciled only `_visibleOptional`; `base.Read` restores the parameter list *from the file*, so any input added to the code after a definition was saved never appeared in that definition again — including Primary ones. Adding an input therefore had no effect on existing files, which is why it kept looking like the work had not been done.
**Solution:** Inverted the tier default to `_hiddenOptional` so every declared input shows unless explicitly hidden, and rewrote `Read` to reconcile the full declared set (inserting missing visible params at their declared index, dropping undeclared unwired ones) for both inputs and outputs.
**Rule:** Adding a param in code is not adding a param to the user's file. After any input change, reopen an existing saved definition and assert the param is present on the capsule — a fresh drag-from-ribbon instance proves nothing about deserialisation.

## Discovery: a file-queue bridge beats the /eval endpoint for driving Grasshopper
**Date:** 2026-08-08
**Problem:** ScriptParasite Remote Control only exists when its component is on the canvas, and its `/eval` JSON parser forbids double quotes, backslashes and newlines, so every string had to be encoded as a char array.
**Root Cause:** `/eval` takes code through a naive JSON string field, and the component is a canvas object rather than session infrastructure.
**Solution:** `Tests/LiveBench/gh_bridge.py` launches at Rhino startup via `/runscript`, opens the Grasshopper editor, and drains a directory of `.py` snippets from a `RhinoApp.Idle` handler — already the UI thread, so no marshalling. Snippets are real files, so quotes, backslashes and newlines are all fine. `Tests/LiveBench/Gh-Bridge.ps1` wraps it (`Start-GhBridge`, `Invoke-GhPy`, `Get-GhCanvas`, `Get-GhReport`).
**Rule:** Use the bridge, not `/eval`, for autonomous Grasshopper work. `Grasshopper.Instances.ActiveCanvas.GetCanvasScreenBuffer(GH_CanvasMode.Export)` gives a real PNG of the canvas — capture and read it back, because red capsules do not show up in text reports.

## Discovery: a locationInMesh inside a building silently inverts the mesh
**Date:** 2026-08-08
**Problem:** snappyHexMesh returned a mesh whose `constant/polyMesh/boundary` held one patch, `geometry`. The tunnel walls were gone and Auto Mesh still reported 49,680 cells and "valid".
**Root Cause:** The seed point was placed a quarter of the way along the flow axis, which for guideline clearances (5H upstream, 15H downstream) lands inside the buildings. snappyHexMesh keeps the region containing the seed, so it kept the inside of the building and discarded the domain. The reported cell count came from `ParseCellCount` reading the combined log, which starts with blockMesh's background grid, so the failure looked like a healthy mesh.
**Solution:** Seed halfway along the upstream clearance, between the inlet and the near face of the geometry. Prefer checkMesh's cell count over the combined log's. Throw when any of the six tunnel patches is missing after meshing.
**Rule:** Read cell counts from the last utility that ran, never from a concatenated log. After meshing, assert the boundary file still lists every patch the boundary conditions expect.
