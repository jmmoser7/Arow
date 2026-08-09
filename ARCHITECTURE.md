# AeroGH Architecture

AeroGH is a single self-contained Grasshopper assembly (`AeroGH.gha`) for early-stage urban
and pedestrian CFD inside Rhino 8. Components on the canvas are engine-neutral: they only
ever speak to the frozen `Core.Model` types and resolve a backend through `SolverRegistry`.
Two `ISolverProvider` implementations are registered — OpenFOAM for steady RANS, driven
through WSL or blueCFD-Core, and FluidX3D for GPU lattice-Boltzmann transient runs. Both
are external processes; neither is bundled.

## Layers

```mermaid
flowchart TB
    subgraph host["Rhino 8 / Grasshopper host"]
        canvas["Grasshopper canvas"]
    end

    subgraph gha["AeroGH.gha (single assembly)"]
        direction TB

        subgraph comp["Components — 9 ribbon panels, 44 components"]
            base["AeroComponentBase (sync)<br/>AeroAsyncComponentBase (long runs)"]
        end

        subgraph goo["AeroGH.Goo — typed wires"]
            goodesc["AeroGoo&lt;T&gt; wrappers + hidden Param_* types<br/>Domain, BoundaryCondition, MeshHandle,<br/>SolverConfig, RunConfig, CaseHandle,<br/>FieldResult, Residuals, AeroSettings"]
        end

        subgraph core["AeroGH.Core / Core.Model — frozen contract"]
            model["Model types: AeroDomain, BoundaryCondition,<br/>MeshSpec, RefinementRegion, MeshHandle,<br/>SolverConfig, RunConfig, CaseHandle,<br/>FieldResult, Residuals"]
            infra["AeroCategories, GuidRegistry, AeroInputs,<br/>AeroDiagnostics, IProgressSink, ISolveMonitor"]
            iface["ISolverProvider + CaseSetup + SolverCapabilities"]
            live["ITransientSolverProvider + ILiveFrameSink<br/>TransientOptions + TransientFrame"]
            reg["SolverRegistry"]
        end

        subgraph engines["AeroGH.Engines"]
            subgraph ofeng["OpenFoam"]
                prov["OpenFoamProvider"]
                writer["OpenFoamDictionaryWriter"]
                exporter["OpenFoamMeshExporter (STL)"]
                runner["OpenFoamRunner"]
                reader["OpenFoamFieldReader"]
                translator["OpenFoamPathTranslator (Windows to WSL)"]
            end
            subgraph fxeng["FluidX3D"]
                fxprov["FluidX3dProvider"]
                fxwriter["FluidX3dCaseWriter (case.cfg)"]
                fxplan["FluidX3dLatticePlan"]
                fxgeom["FluidX3dGeometry (binary STL)"]
                fxrunner["FluidX3dRunner (detect + probe)"]
                fxcodec["FluidX3dFrameCodec (AFX1)"]
                fxbridge["Resources/aerogh_setup.cpp<br/>(embedded C++ bridge)"]
            end
            priority["AssemblyPriority per engine (GH_AssemblyPriority)"]
        end
    end

    subgraph ext["External — not bundled"]
        wsl["WSL / Ubuntu"]
        blue["blueCFD-Core (MSYS)"]
        of["OpenFOAM CLI<br/>blockMesh, surfaceFeatureExtract,<br/>snappyHexMesh, checkMesh, simpleFoam"]
        fx["FluidX3D executable<br/>built by the user with the bridge"]
        disk["Case directory on disk<br/>OpenFOAM: 0/, constant/, system/<br/>FluidX3D: case.cfg, geometry.stl, live/, export/"]
    end

    canvas --> base
    base --> goodesc
    goodesc --> model
    base --> infra
    base --> reg
    reg --> iface
    iface -.implemented by.-> prov
    iface -.implemented by.-> fxprov
    live -.implemented by.-> fxprov
    priority -.registers at load.-> reg

    prov --> writer
    prov --> exporter
    prov --> runner
    prov --> reader
    runner --> translator

    fxprov --> fxwriter
    fxprov --> fxplan
    fxprov --> fxgeom
    fxprov --> fxrunner
    fxprov --> fxcodec
    fxwriter --> fxbridge

    writer --> disk
    exporter --> disk
    fxwriter --> disk
    fxgeom --> disk
    runner --> wsl
    runner --> blue
    wsl --> of
    blue --> of
    fxrunner --> fx
    of --> disk
    fx --> disk
    disk --> reader
    disk --> fxcodec
```

## Solve pipeline

The ribbon panels are numbered so they render in pipeline order rather than alphabetically.
Data flows left to right along typed wires.

```mermaid
flowchart LR
    rhino["Rhino geometry<br/>(buildings, terrain, context)"]

    subgraph p1["01 Geometry"]
        dom["WindDomainBox<br/>WindDomainCylindrical<br/>TerrainDomain (stub)"]
        insp["DomainInspector"]
    end

    subgraph p2["02 Boundary"]
        bc["AblInflow, UniformInflow,<br/>BoundaryTag, ThermalBoundary,<br/>PorousZone, OpeningVent"]
    end

    subgraph p3["03 Meshing"]
        refine["RefinementRegion<br/>MeshGrading (stub)"]
        automesh["AutoMesh (async)"]
        qc["MeshQualityCheck"]
    end

    subgraph p4["04 Solver"]
        cfg["SolverSettings<br/>RunSettings"]
        run["WindSimulation (async)<br/>TransientSimulation (async, live)<br/>MultiDirection / Cloud (stubs)"]
    end

    subgraph p6["06 Results"]
        load["LoadResults, ProbePoints,<br/>SectionPlaneField, SurfaceField"]
        conv["ConvergenceInspector"]
    end

    subgraph p7["07 Visualization"]
        viz["Streamlines, VectorGlyphs,<br/>ResultLegend, Isosurface (stub)"]
    end

    rhino --> dom
    dom -->|AeroDomain| insp
    dom -->|AeroDomain| automesh
    refine -->|RefinementRegion| automesh
    automesh -->|MeshHandle| qc
    automesh -->|"CaseHandle + MeshHandle"| run
    bc -->|BoundaryCondition list| run
    cfg -->|"SolverConfig, RunConfig"| run
    run -->|CaseHandle solved| load
    run -->|Residuals| conv
    run -->|"TransientFrame (live)"| vp["Rhino viewport"]
    load -->|FieldResult| viz
```

## Solver abstraction

Everything above `ISolverProvider` is engine-neutral. `SolverRegistry` is the only lookup
path, so adding an engine means implementing the interface and registering it at assembly
load — no component changes.

```mermaid
classDiagram
    class ISolverProvider {
        <<interface>>
        +SolverEngine Engine
        +string DisplayName
        +SolverCapabilities Capabilities
        +bool IsAvailable(out string detail)
        +CaseHandle WriteCase(CaseSetup, IProgressSink)
        +MeshHandle Mesh(CaseHandle, MeshSpec, IProgressSink, CancellationToken)
        +void Solve(CaseHandle, SolverConfig, RunConfig, ISolveMonitor, CancellationToken)
        +FieldResult ReadField(CaseHandle, string field, double time, IReadOnlyList~Point3d~ samples)
    }

    class SolverRegistry {
        +Register(ISolverProvider)
        +Resolve(SolverEngine) ISolverProvider
    }

    class CaseSetup {
        +string ProjectDirectory
        +string Name
        +AeroDomain Domain
        +List~BoundaryCondition~ BoundaryConditions
        +MeshSpec Mesh
        +SolverConfig Solver
        +RunConfig Run
    }

    class SolverCapabilities {
        +bool SupportsBuoyancy
        +bool SupportsTransient
        +bool SupportsGpu
        +bool SupportsMultiDirection
        +bool RequiresWatertightGeometry
        +StudyType~array~ SupportedStudies
    }

    class ITransientSolverProvider {
        <<interface>>
        +bool SupportsLivePreview
        +void SolveTransient(CaseHandle, SolverConfig, RunConfig, TransientOptions, ILiveFrameSink, ISolveMonitor, CancellationToken)
    }

    class ILiveFrameSink {
        <<interface>>
        +bool WantsFrames
        +void Publish(TransientFrame)
    }

    class OpenFoamProvider
    class OpenLbProvider
    class FluidX3dProvider
    class FfdProvider

    ISolverProvider <|.. OpenFoamProvider : implemented
    ISolverProvider <|.. FluidX3dProvider : implemented
    ITransientSolverProvider <|.. FluidX3dProvider : implemented
    ISolverProvider <|.. OpenLbProvider : planned
    ISolverProvider <|.. FfdProvider : planned

    ITransientSolverProvider ..> ILiveFrameSink : publishes to
    SolverRegistry o-- ISolverProvider
    ISolverProvider ..> CaseSetup : consumes
    ISolverProvider ..> SolverCapabilities : exposes
```

`ITransientSolverProvider` is an optional capability rather than a second registry.
Components resolve a provider the usual way and then test it for the interface, so an
engine that cannot stream is skipped by feature test instead of being special-cased, and
adding a streaming engine still means touching no component.

## Live transient view

`TransientSimulation` is the one place where a picture updates without Grasshopper
recomputing. Expiring the component on every frame would re-solve everything downstream
several times a second, so the frame path deliberately bypasses the solution:

```mermaid
sequenceDiagram
    participant U as User
    participant C as TransientSimulationComponent
    participant V as LiveFlowPreview (ILiveFrameSink)
    participant P as FluidX3dProvider
    participant X as FluidX3dRunner
    participant FX as FluidX3D process
    participant D as case/live/*.afx
    participant R as Rhino viewport

    U->>C: Solve = true
    C->>V: Start (hook RhinoApp.Idle)
    C->>P: WriteCase — case.cfg, geometry.stl, aerogh/setup.cpp
    C->>P: SolveTransient(..., frames = V, token)
    P->>X: launch with AEROGH_CASE set
    X->>FX: child process
    loop while solving
        FX->>D: write frame_nnnnnn.afx (tmp + rename)
        FX-->>X: AEROGH STEP step=… umax=…
        X-->>P: status line
        P->>D: read newest frame, delete stale ones
        P->>V: Publish(TransientFrame)
        Note over V: solver thread only parks the frame
        R-->>V: idle tick
        V->>V: rebuild section, advect tracers
        V->>R: Views.Redraw()
    end
    U->>C: Solve = false (or cancel)
    C->>X: token cancelled
    X->>FX: write stop.txt, wait, then kill
    FX->>D: export/final.afx
    P->>V: Publish(final frame)
    P-->>C: CaseHandle solved + Residuals (u_max series)
    C->>V: Stop(session)
    C->>C: deliver outputs, one solution pass
```

Three details make this behave:

- **The engine owns the frame rate.** The bridge adapts its batch size to the interval
  AeroGH asked for, so the solver is never interrupted mid-step to satisfy the viewport.
- **The sink never blocks.** `Publish` stores one frame under a lock and returns; older
  frames are dropped rather than queued, because a live view wants the newest state, not
  a backlog.
- **Tracers advect on wall-clock time.** Particles move a distance derived from elapsed
  seconds rather than one hop per frame, so the flow stays smooth at 4 frames a second,
  and substeps are capped to the cell size so particles cannot tunnel through walls.

## Component base hierarchy

```mermaid
classDiagram
    class GH_Component
    class IGH_VariableParameterComponent {
        <<interface>>
    }
    class AeroComponentBase {
        +RegisterAeroInputs(AeroInputs)
        +GetData(DA, name, ref value)
        +ReportStub()
        #PrimaryAndOptionalInputTiers()
    }
    class AeroAsyncComponentBase {
        #RunBackgroundWorker()
        #ReportProgressAndCancellation()
        #RedrawCanvasOnCompletion()
    }

    GH_Component <|-- AeroComponentBase
    IGH_VariableParameterComponent <|.. AeroComponentBase
    AeroComponentBase <|-- AeroAsyncComponentBase

    AeroComponentBase <|-- WindDomainBoxComponent
    AeroComponentBase <|-- AblInflowComponent
    AeroComponentBase <|-- LoadResultsComponent
    AeroComponentBase <|-- StreamlinesComponent
    AeroAsyncComponentBase <|-- AutoMeshComponent
    AeroAsyncComponentBase <|-- WindSimulationComponent
    AeroAsyncComponentBase <|-- TransientSimulationComponent
```

## Async run sequence

Long-running mesh and solve work never blocks the Grasshopper solver thread. The async base
spawns a worker, streams progress into the component `Message`, and schedules a canvas
redraw when the engine process exits.

```mermaid
sequenceDiagram
    participant U as User
    participant C as WindSimulationComponent
    participant R as SolverRegistry
    participant P as OpenFoamProvider
    participant W as OpenFoamDictionaryWriter
    participant X as OpenFoamRunner
    participant F as OpenFoamFieldReader
    participant OF as OpenFOAM (WSL / blueCFD)

    U->>C: expire / recompute
    C->>R: Resolve(SolverConfig.Engine)
    R-->>C: ISolverProvider
    C->>P: IsAvailable(out detail)
    C->>C: start background worker
    C->>P: WriteCase(CaseSetup, progress)
    P->>W: write controlDict, fvSchemes, fvSolution, 0/*
    W-->>P: CaseHandle (case directory)
    C->>P: Solve(case, solver, run, monitor, token)
    P->>X: launch solver process
    X->>OF: simpleFoam (or buoyant solver)
    loop each iteration
        OF-->>X: log line
        X-->>C: residuals + progress via ISolveMonitor
        C-->>U: Message update
    end
    OF-->>X: exit code
    X-->>P: RunResult
    P-->>C: CaseHandle (Solved = true) + Residuals
    C->>C: schedule canvas redraw
    C->>P: ReadField(case, "U", time, samples)
    P->>F: parse field files
    F-->>C: FieldResult
```

## Repository layout

```mermaid
flowchart TB
    root["AeroGH/"]

    root --> sln["AeroGH.sln / AeroGH.csproj<br/>net7.0-windows, net7.0, net48"]
    root --> info["AeroGHInfo.cs (GH_AssemblyInfo)"]
    root --> guide["COMPONENT_GUIDE.md (frozen contract)"]
    root --> vsc[".vscode/ + Properties/<br/>Rhino attach, hot-reload task"]

    root --> coredir["Core/"]
    coredir --> coremodel["Core/Model/ — CFD data types"]
    coredir --> coreinfra["Base classes, enums, registry,<br/>GUID registry, diagnostics"]

    root --> goodir["Goo/ — AeroGoo.cs, AeroParams.cs"]

    root --> engdir["Engines/ — InstallEnginesComponent"]
    engdir --> ofdir["Engines/OpenFoam/ — provider, runner,<br/>dictionary writer, field reader,<br/>assembly priority"]
    engdir --> fxdir["Engines/FluidX3D/ — provider, runner,<br/>case writer, lattice plan, frame codec,<br/>README.md, Resources/aerogh_setup.cpp"]

    root --> compdir["Components/"]
    compdir --> c1["Geometry, Boundary, Meshing, Solver"]
    compdir --> c2["Buoyancy, Results, Visualization,<br/>Climate, Utilities"]
```

## Design constraints

- **Single self-contained assembly.** Runtime NuGet dependencies would break Grasshopper's
  COFF hot-reload loop, so `Grasshopper` is referenced with `ExcludeAssets="runtime"` and no
  third-party runtime packages are shipped.
- **Frozen foundation.** `Core/` and `Goo/` are the contract every component builds against;
  components consume and emit only those types.
- **No generated GUIDs.** Component and param GUIDs come from `GuidRegistry` so definitions
  keep resolving across releases.
- **Engines stay behind a process boundary.** Providers shell out to CLI tools rather than
  linking native solver libraries, which keeps the `.gha` portable. FluidX3D is no
  exception: it is a child process that exchanges a case folder on disk, not a linked
  OpenCL dependency.
- **Engines are not bundled.** OpenFOAM must be installed via WSL or blueCFD-Core, and
  FluidX3D must be compiled once with the AeroGH bridge; `InstallEnginesComponent` detects
  both and prints the recipe. The bridge source is embedded in the `.gha` and written into
  every case folder, so the file a user compiles always matches the protocol the installed
  AeroGH speaks — and the runner probes for its version banner rather than trusting a file
  name.
- **Live view never expires the solution.** Frames reach the viewport through
  `ILiveFrameSink` and a Rhino idle tick. Recomputing the definition to animate would
  re-run every downstream component at frame rate.

## Current status

| Area | State |
| --- | --- |
| Ribbon panels | 9 |
| Components | 44 (about 28 implemented, 16 scaffolded stubs) |
| Goo / param pairs | 9 |
| Registered engines | 2 (OpenFOAM steady, FluidX3D transient + live); OpenLB and FFD are enum-only |
| Icons | none yet (all components return `null`) |
| Tests | none |
| CI | none |
