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

## Discovery: w64devkit g++ needs its own bin on PATH
**Date:** 2026-08-08
**Problem:** FluidX3D Auto Mesh failed with `g++.exe: fatal error: cannot execute 'as': CreateProcess: No such file or directory`, then the balloon said "Parallel (MPI) run failed."
**Root Cause:** (1) The compiler is invoked by absolute path (`...\w64devkit\bin\g++.exe`) but `as.exe`/`ld.exe` sit beside it and are resolved via PATH, which Rhino does not include. (2) The MPI diagnostic regex was the bare substring `mpi`, which matches inside the word `compilation`.
**Solution:** `FluidX3dBuilder.CompileNatively` prepends the compiler's directory to PATH for that child process only (`ProcessRunner` now accepts an environment overlay). The MPI rule is `\bmpi\b`, and a separate rule catches g++/ld failures.
**Rule:** Never invoke a portable MinGW toolchain by absolute path without putting its bin directory on the child PATH. Never use an unanchored `mpi` regex against compiler logs.

## Discovery: both engines share one authored Grasshopper definition
**Date:** 2026-08-08
**Problem:** Need a repeatable end-to-end proof for OpenFOAM and FluidX3D that is not "hope TestCaseOne still wires."
**Root Cause:** TestCaseOne is a hand-built example; engine swaps need Engine + lattice knobs set on Solver/Run/AutoMesh together.
**Solution:** `Build-AeroWorkflow -Engine OpenFOAM|FluidX3D` in `Gh-Bridge.ps1` emits `Tests/LiveBench/workflows/W_OpenFOAM.gh` / `W_FluidX3D.gh` with every Primary input populated, then opens the saved file. Verified: OpenFOAM draft mesh 15.3k cells + 400-iter solve with varied probes; FluidX3D 322.6k lattice, compile+30 s run, stationarity 0.00% drift, probes ~5.2–5.5 m/s against 8 m/s inlet.
**Rule:** After engine or input-surface changes, rebuild both workflow files, solve, capture the canvas, and read the PNG. Do not claim FluidX3D works from a planner unit test alone.

## Discovery: implementing IGH_VariableParameterComponent is not implementing variable parameters
**Date:** 2026-08-08
**Problem:** Repeated claims that variable parameters were implemented, while no component ever showed a ZUI "+" or "-" zipper. 84 declared secondary inputs were unreachable except through a right-click submenu, and a previous pass "fixed" that by flattening almost everything to `InputTier.Primary`, which made capsules enormous and left the mechanism dead.
**Root Cause:** `AeroComponentBase` declared the interface but stubbed all four UI methods (`CanInsertParameter`/`CanRemoveParameter` returned `false`, `CreateParameter` returned `null`), with a comment saying the zippers were "confusing". The interface buys two separate things -- the ZUI zippers *and* verbatim serialisation of the parameter list -- and taking only the second while keeping the first switched off still counts as "implements IGH_VariableParameterComponent".
**Solution:** Adopted Rhino.Inside.Revit's `ZuiComponent` model. Visibility is no longer tracked in a side table (`_hiddenOptional` is gone); it *is* the live `Params` list, which Grasshopper serialises for free, so save/reload, copy/paste and undo all carry the user's choice. `HiddenSlotInGap` bounds each gap by the declared positions of its two neighbours, so a "+" only ever offers the parameter that sorts into that exact slot and the stack stays in declaration order.
**Rule:** "Implements the interface" is not evidence. Assert `CanInsertParameter` returns true somewhere, and read a zoomed screenshot showing the zippers.

## Discovery: ZUI zippers need zoom ~4 and cannot appear in GetCanvasScreenBuffer
**Date:** 2026-08-08
**Problem:** Canvas captures never showed the "+"/"-" zippers, at any zoom, making the ZUI impossible to verify visually.
**Root Cause:** Two things. (1) `GH_Canvas.ZoomFadeHigh` gates every zipper and stays at 0 until roughly `Viewport.Zoom == 4`; it reaches 255 near zoom 6. (2) `GetCanvasScreenBuffer` renders offscreen at a fixed scale and never updates the `ZoomFade*` statics, so zippers can never appear in it no matter what the viewport says. `Viewport.Focus` is also useless here because it clamps to `ZoomDefault` (1.0).
**Solution:** `Tests/LiveBench/zui_shot.py` sets `Viewport.Zoom` explicitly, calls `ComputeProjection` then `Invalidate` + `Update` to force a real paint, makes the editor `TopMost` (BringToFront only reorders within the app, so the IDE window otherwise ends up in the screenshot), and grabs the pixels with `Graphics.CopyFromScreen`.
**Rule:** To photograph any high-zoom Grasshopper UI, screen-grab a topmost window at zoom >= 6. `GetCanvasScreenBuffer` proves nothing about zoom-gated graphics.

## Discovery: capsule-edge buttons must render in the Overlay channel
**Date:** 2026-08-08
**Problem:** The bulk show/hide chevrons were drawn twice their intended size and the bottom one was half-buried under the capsule outline at deep zoom.
**Root Cause:** Size was a fixed 3.0 radius. Measured against Grasshopper's own zippers in a 4x crop of a zoom-12 screen grab, a native zipper is ~41 px across at that zoom, i.e. a radius of 1.5 canvas units -- exactly half what we were drawing. Drawing at the end of `GH_CanvasChannel.Objects` also puts the button under graphics painted later in that same channel, which is why the runtime-message bar buried it.
**Solution:** Render in `GH_CanvasChannel.Overlay`, which runs after every object, at a rest radius of 1.5. A button that is not drawn is now also not clickable -- the collapse circle sits on the top edge where users grab to drag, so an invisible hit target there silently ate parameters.
**Rule:** Never make an undrawn hit target clickable, and never assume `Objects` is the topmost channel. Size custom canvas furniture by measuring pixels against the native control in the same screenshot, not by picking a constant.

## Discovery: hover on custom canvas widgets requires an explicit Invalidate
**Date:** 2026-08-08
**Problem:** The disclosure chevrons had no hover feedback. An earlier attempt scaled the radius by cursor distance read from `Cursor.Position` inside `Render`, which never visibly changed anything.
**Root Cause:** Reading the cursor during `Render` only samples wherever the mouse happened to be at the last repaint, and a bare mouse move over the canvas does not schedule one. The size therefore only updated when some unrelated event forced a paint.
**Solution:** Track a discrete hovered flag in `RespondToMouseMove`, and call `sender.Invalidate()` on the transition (only on the transition, or every mouse move repaints the canvas). Rest 1.5 / hover 2.25 radius plus an amber ring. `ExpireLayout` clears the flag, because the canvas stops sending moves once the cursor leaves the component and the button would otherwise stay stuck hovered.
**Rule:** Hover state belongs in `RespondToMouseMove` with an explicit invalidate, never sampled from `Cursor.Position` during `Render`. Prove it by setting `System.Windows.Forms.Cursor.Position` to the projected button centre and screen-grabbing -- that posts a real `WM_MOUSEMOVE` and exercises the same path a human does (`Tests/LiveBench/zui_hover.py`).

## Discovery: domain Base Plane must drive analysis wind, not only the Brep
**Date:** 2026-08-09
**Problem:** Rotating Wind Domain (Box) Base Plane correctly rotated the domain Brep and the frame-aligned analysis region, but the solver wind stayed locked to the ABL/Uniform meteorological bearing (default world north / -Y).
**Root Cause:** `WindFrame(basePlane, 0)` built `AeroDomain.Frame` for geometry and inlet-face selection, while `BoundaryResolver.FlowDirection` and the OpenFOAM/FluidX3D writers still read `BoundaryCondition.DirectionDegrees` in world axes. Geometry and velocity therefore disagreed on any non-trivial rotation.
**Solution:** `BoundaryResolver.FlowDirection(bc, domain)` prefers `domain.Frame.XAxis` whenever a wind frame exists (air always travels downstream from the upstream face). Inlet patches carry that vector into `0/U` `flowDirection` / fixedValue, and FluidX3D planning uses the same overload. Wind Domain (Cylindrical) gained the same Base Plane → Frame path so turntable domains rotate Brep, axis, and wind together. ABL/Uniform Dir remains for legacy domains without a frame.
**Rule:** Rotating a wind domain must rotate three things in lockstep: the boundary Brep, the analysis region/frame, and the analysis wind vector. Never let an inflow bearing silently override `AeroDomain.Frame.XAxis`. Prove with a golden/unit case where Frame and `DirectionDegrees` disagree.

## Discovery: Draw Full Names paints NickName, not Name
**Date:** 2026-08-09
**Problem:** With Display → Draw Full Names on, Wind Domain (Box) still showed Up/Dn/L/R instead of Upstream/Downstream/Left/Right.
**Root Cause:** Grasshopper's full-name mode is a nickname rewrite: it copies `Name` into `NickName` (and recreates components when turning off). `VariableParameterMaintenance` then forced `NickName` back to the short declared nick, undoing the mode. Dynamically registered params are especially exposed.
**Solution:** Set `NickName = CanvasFullNames ? Name : declaredNick` in AeroInputs/AeroOutputs factories and in `VariableParameterMaintenance`, and refresh on `CentralSettings.CanvasFullNamesChanged`.
**Rule:** Never assign a fixed short `NickName` without honouring `CentralSettings.CanvasFullNames`. Prove by toggling Display → Draw Full Names on Wind Domain (Box) and reading Upstream/Downstream on the capsule.
