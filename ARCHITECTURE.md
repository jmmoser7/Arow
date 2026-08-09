# AeroGH Architecture

AeroGH is a single self-contained Grasshopper assembly (`AeroGH.gha`) for early-stage urban
and pedestrian CFD inside Rhino 8. Components on the canvas are engine-neutral: they only
ever speak to the frozen `Core.Model` types and resolve a backend through `SolverRegistry`.
OpenFOAM is currently the only registered `ISolverProvider`, and it is driven out-of-process
through WSL or blueCFD-Core.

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
            reg["SolverRegistry"]
        end

        subgraph engines["AeroGH.Engines"]
            prov["OpenFoamProvider"]
            writer["OpenFoamDictionaryWriter"]
            exporter["OpenFoamMeshExporter (STL)"]
            runner["OpenFoamRunner"]
            reader["OpenFoamFieldReader"]
            translator["OpenFoamPathTranslator (Windows to WSL)"]
            priority["OpenFoamAssemblyPriority (GH_AssemblyPriority)"]
        end
    end

    subgraph ext["External — not bundled"]
        wsl["WSL / Ubuntu"]
        blue["blueCFD-Core (MSYS)"]
        of["OpenFOAM CLI<br/>blockMesh, surfaceFeatureExtract,<br/>snappyHexMesh, checkMesh, simpleFoam"]
        disk["Case directory on disk<br/>0/, constant/, system/, log files"]
    end

    canvas --> base
    base --> goodesc
    goodesc --> model
    base --> infra
    base --> reg
    reg --> iface
    iface -.implemented by.-> prov
    priority -.registers at load.-> reg

    prov --> writer
    prov --> exporter
    prov --> runner
    prov --> reader
    runner --> translator

    writer --> disk
    exporter --> disk
    runner --> wsl
    runner --> blue
    wsl --> of
    blue --> of
    of --> disk
    disk --> reader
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
        run["WindSimulation (async)<br/>MultiDirection / Transient / Cloud (stubs)"]
    end

    subgraph p6["06 Results"]
        load["CreateField, CaseInspector, ProbePoints,<br/>SectionPlaneField, SurfaceField"]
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

    class OpenFoamProvider
    class OpenLbProvider
    class FluidX3dProvider
    class FfdProvider

    ISolverProvider <|.. OpenFoamProvider : implemented
    ISolverProvider <|.. OpenLbProvider : planned
    ISolverProvider <|.. FluidX3dProvider : planned
    ISolverProvider <|.. FfdProvider : planned

    SolverRegistry o-- ISolverProvider
    ISolverProvider ..> CaseSetup : consumes
    ISolverProvider ..> SolverCapabilities : exposes
```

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
    AeroComponentBase <|-- CreateFieldComponent
    AeroComponentBase <|-- CaseInspectorComponent
    AeroComponentBase <|-- StreamlinesComponent
    AeroAsyncComponentBase <|-- AutoMeshComponent
    AeroAsyncComponentBase <|-- WindSimulationComponent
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

    root --> engdir["Engines/"]
    engdir --> ofdir["Engines/OpenFoam/ — provider, runner,<br/>dictionary writer, field reader,<br/>assembly priority, install component"]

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
  linking native solver libraries, which keeps the `.gha` portable.
- **Engine is not bundled.** OpenFOAM must be installed via WSL or blueCFD-Core;
  `InstallEnginesComponent` detects it and reports install guidance.

## Current status

| Area | State |
| --- | --- |
| Ribbon panels | 9 |
| Components | 45 (about 28 implemented, 17 scaffolded stubs) |
| Goo / param pairs | 9 |
| Registered engines | 1 (OpenFOAM); OpenLB, FluidX3D, FFD are enum-only |
| Icons | none yet (all components return `null`) |
| Tests | none |
| CI | none |
