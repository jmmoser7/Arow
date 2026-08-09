# AeroGH Architecture

AeroGH is a single self-contained Grasshopper assembly (`AeroGH.gha`) for early-stage urban
and pedestrian CFD inside Rhino 8. Components on the canvas are engine-neutral: they state
what the case *is* and resolve a backend through `SolverRegistry`. Two providers are
registered — OpenFOAM (steady RANS, the validated tier) and FluidX3D (lattice-Boltzmann LES,
the preview tier) — and both are driven out-of-process.

## The intent layer

The canvas describes a case; it does not describe a solve. That separation is the whole
architecture, and it exists because the two engines disagree about almost everything below
it.

| | OpenFOAM | FluidX3D |
| --- | --- | --- |
| Discretization | body-fitted unstructured polyhedra, locally refined | one uniform Cartesian lattice |
| Boundaries | named mesh patches with dictionary entries | per-cell bitflags |
| Units | SI throughout | lattice units; `dt` and `tau` follow from `dx` |
| Time | steady state by iteration | inherently transient; steady means a time mean |
| Setup | declarative dictionaries | generated C++ compiled per feature set |
| Near-wall | wall functions, roughness `z0`, prism layers | no-slip bounce-back only |

A contract shaped like one of these cannot express the other. `CaseIntent` states the case in
terms both can answer, and each provider decides how to realize it.

```mermaid
flowchart TB
    subgraph neutral ["Core — engine-neutral intent"]
        intent["CaseIntent<br/>domain, geometry, boundaries,<br/>FluidProperties, ResolutionIntent,<br/>StudyIntent, OutputRequest"]
        resolver["BoundaryResolver<br/>→ BoundaryLayout of ResolvedBoundary"]
        vocab["CanonicalField + IFieldVocabulary"]
        caps["EngineCapabilities<br/>Explain(intent) → CapabilityNote[]"]
    end

    subgraph collab ["Per-engine collaborators"]
        plan["IDiscretizationPlanner<br/>→ DiscretizationPlan"]
        scale["IScalingPolicy → Scaling"]
        emit["ICaseEmitter → CaseArtifacts"]
        launch["IEngineLauncher<br/>Prepare then Run → RunTelemetry"]
        read["IResultSource → FieldResult"]
        probe["IToolchainProbe"]
    end

    intent --> resolver --> plan --> scale --> emit --> launch --> read
    caps --> intent
    vocab --> read
```

`ISolverProvider` survives as a thin façade composing the collaborators, so `SolverRegistry`
and every component on the canvas are unaware of the split.

### Core primitives

- **`CaseIntent`** — the case: `AeroDomain`, geometry, `BoundaryCondition` list,
  `FluidProperties` (nu, rho, beta, Tref, g), `ResolutionIntent`, `StudyIntent`,
  `OutputRequest`, `RunConfig`, `AeroSettings`. `CaseSetup` is an adapter over it
  (`ToIntent` / `FromIntent`) so definitions built against the old shape keep working.
- **`ResolutionIntent`** — the accuracy dial stated neutrally: `CellsAcrossBuilding`
  (COST 732 asks for at least ten across the narrowest building), `BaseCellSize`,
  `QualityPreset`, `RefinementDepth`. It owns the sizing math, so a refining engine and a
  uniform one derive their cell sizes from the same arithmetic. snappyHexMesh-only knobs
  (surface levels, prism layers, grading ratios) travel in `AeroSettings` under schema
  `openfoam.snappy`.
- **`BoundaryResolver`** — decides which part of the domain each condition applies to, as
  `RegionKind` (`InflowFace`, `OutflowFace`, `LateralFace`, `TopFace`, `Ground`,
  `GeometrySurface`, `ExplicitSurfaces`, `Volume`). The rule that the inlet is the wall the
  wind blows into is physics, not OpenFOAM. OpenFOAM maps regions to patch names; FluidX3D
  maps them to cell-index predicates.
- **`Scaling` / `IScalingPolicy`** — the unit system, and the constraints on choosing it.
  `IdentityScaling` is an SI pass-through. `LatticeScaling` derives
  `dt = (u_lattice / u_physical) · dx` and `tau = 3·nu_lattice + 1/2`, and warns when `tau`
  sits on the stability limit, when it exceeds 3, when the lattice Mach number passes 0.17,
  or when the cell Reynolds number says the near-wall layer is unresolved.
- **`DiscretizationPlan`** — what the engine committed to before it did any work: strategy,
  cell size, lattice dimensions, cell count, estimated memory, step count, physical duration,
  the `Scaling`, and warnings. `MeshHandle` keeps its GUID but now carries a plan, and its
  meaning shifted from "mesh written to disk" to "discretization committed".
- **`CanonicalField` / `IFieldVocabulary`** — a quantity by meaning rather than by an
  engine's spelling, with an optional derivation. FluidX3D has no pressure field, so
  `PressureGauge` comes out of the lattice equation of state: the density fluctuation about
  the reference, times `(dx/dt)²/3`, divided by the reference density, which lands in
  m²/s² — the same kinematic pressure the OpenFOAM path returns, so the two are comparable.
  The derivation travels with the result as a note.
- **`EngineCapabilities`** — the physics gaps that change an answer, not a feature list:
  `SupportsRoughnessZ0`, `SupportsWallFunctions`, `SupportsSteadyState`,
  `SupportsLocalRefinement`, `SupportsPrismLayers`, `SupportsNonAxisAlignedDomain`,
  `RequiresCompile`, `FidelityTier`. `Explain(CaseIntent)` returns notes for *this* case:
  Warnings for case mismatches (raised as balloons), Info for permanent engine traits
  (report / description only — not a Warning on every solve).
- **`RunTelemetry`** — generalizes `Residuals`: a residual series from RANS, or a
  stationarity metric from LBM. Convergence Inspector reads either through a residual-shaped
  view with a metric label.

### Fidelity tiers

FluidX3D registers as `FidelityTier.Preview` and says so on every solve. It has only no-slip
bounce-back, so `BoundaryCondition.RoughnessZ0` cannot be honoured and near-wall resolution
is capped by the uniform grid. Pedestrian comfort criteria stay on the OpenFOAM path.

## Layers

```mermaid
flowchart TB
    subgraph host["Rhino 8 / Grasshopper host"]
        canvas["Grasshopper canvas"]
    end

    subgraph gha["AeroGH.gha (single assembly)"]
        direction TB

        subgraph comp["Components — 9 ribbon panels"]
            base["AeroComponentBase (sync)<br/>AeroAsyncComponentBase (long runs)"]
        end

        subgraph goo["AeroGH.Goo — typed wires"]
            goodesc["AeroGoo&lt;T&gt; wrappers + Param_* types<br/>Domain, BoundaryCondition, MeshHandle,<br/>SolverConfig, RunConfig, CaseHandle,<br/>FieldResult, Residuals, AeroSettings"]
        end

        subgraph core["AeroGH.Core / Core.Model"]
            model["Intent: CaseIntent, ResolutionIntent,<br/>FluidProperties, StudyIntent, OutputRequest<br/>Plan: DiscretizationPlan, Scaling<br/>Results: FieldResult, RunTelemetry"]
            neutral2["BoundaryResolver, CanonicalField,<br/>EngineCapabilities, AblProfile, GeometryMath"]
            iface["ISolverProvider façade<br/>+ collaborator interfaces"]
            reg["SolverRegistry"]
        end

        subgraph engines["AeroGH.Engines"]
            common["Common: StlWriter, ProcessRunner,<br/>EngineSettingsStore"]
            ofp["OpenFoam: Provider, Planner, CaseEmitter,<br/>DictionaryWriter, Launcher, Runner,<br/>ResultSource, FieldReader, Vocabulary,<br/>Toolchain, PathTranslator"]
            fx3d["FluidX3D: Provider, Planner, SetupEmitter,<br/>DefinesPatcher, Builder, Launcher,<br/>ResultSource, VtkReader, Lattice, Toolchain"]
        end
    end

    subgraph ext["External — not bundled"]
        wsl["WSL / Ubuntu or blueCFD-Core"]
        of["OpenFOAM CLI<br/>blockMesh, snappyHexMesh,<br/>checkMesh, simpleFoam / foamRun"]
        cl["OpenCL runtime + C++ toolchain<br/>FluidX3D source tree"]
        disk["Case directory on disk"]
    end

    canvas --> base
    base --> goodesc
    goodesc --> model
    base --> reg
    reg --> iface
    iface -.implemented by.-> ofp
    iface -.implemented by.-> fx3d

    ofp --> common
    fx3d --> common
    ofp --> wsl --> of --> disk
    fx3d --> cl --> disk
    disk --> ofp
    disk --> fx3d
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
        cfg["SolverSettings — engine, study, fluid<br/>RunSettings — budget, duration, averaging"]
        run["WindSimulation (async)<br/>MultiDirection / Transient / Cloud (stubs)"]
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
    load -->|FieldResult| viz
```

## Solver abstraction

`SolverRegistry` is the only lookup path, so adding an engine means implementing the
collaborators and registering the façade at assembly load — no component changes.

```mermaid
classDiagram
    class ISolverProvider {
        <<interface>>
        +SolverEngine Engine
        +string DisplayName
        +EngineCapabilities Capabilities
        +bool IsAvailable(out string detail)
        +CaseHandle WriteCase(CaseSetup, IProgressSink)
        +MeshHandle Mesh(CaseHandle, MeshSpec, IProgressSink, CancellationToken)
        +void Solve(CaseHandle, SolverConfig, RunConfig, ISolveMonitor, CancellationToken)
        +FieldResult ReadField(CaseHandle, string field, double time, IReadOnlyList~Point3d~ samples)
    }

    class IDiscretizationPlanner {
        <<interface>>
        +DiscretizationPlan Plan(CaseIntent)
    }
    class IScalingPolicy {
        <<interface>>
        +Scaling Resolve(CaseIntent, double cellSize)
    }
    class ICaseEmitter {
        <<interface>>
        +CaseArtifacts Emit(CaseIntent, DiscretizationPlan, BoundaryLayout, string, IProgressSink)
    }
    class IEngineLauncher {
        <<interface>>
        +MeshHandle Prepare(CaseHandle, CaseIntent, DiscretizationPlan, IProgressSink, CancellationToken)
        +RunTelemetry Run(CaseHandle, CaseIntent, ISolveMonitor, CancellationToken)
    }
    class IResultSource {
        <<interface>>
        +IFieldVocabulary Vocabulary
        +FieldResult Read(CaseHandle, FieldReadRequest)
    }
    class IToolchainProbe {
        <<interface>>
        +bool IsAvailable(out string detail)
        +string Describe()
    }

    class EngineCapabilities {
        +bool SupportsRoughnessZ0
        +bool SupportsWallFunctions
        +bool SupportsSteadyState
        +bool SupportsLocalRefinement
        +bool SupportsPrismLayers
        +bool SupportsNonAxisAlignedDomain
        +bool RequiresCompile
        +FidelityTier FidelityTier
        +Explain(CaseIntent) CapabilityNote[]
    }

    class OpenFoamProvider
    class FluidX3dProvider
    class OpenLbProvider
    class FfdProvider

    ISolverProvider <|.. OpenFoamProvider : registered
    ISolverProvider <|.. FluidX3dProvider : registered
    ISolverProvider <|.. OpenLbProvider : planned
    ISolverProvider <|.. FfdProvider : planned

    ISolverProvider o-- IDiscretizationPlanner
    ISolverProvider o-- IScalingPolicy
    ISolverProvider o-- ICaseEmitter
    ISolverProvider o-- IEngineLauncher
    ISolverProvider o-- IResultSource
    ISolverProvider o-- IToolchainProbe
    ISolverProvider ..> EngineCapabilities : exposes
```

## The two engines, concretely

### OpenFOAM

Declarative. `OpenFoamCaseEmitter` writes dictionaries through `OpenFoamDictionaryWriter`,
`OpenFoamLauncher` shells out through `OpenFoamRunner` (WSL or blueCFD-Core, path
translation in `OpenFoamPathTranslator`), and `OpenFoamResultSource` reads the time
directories back. `IdentityScaling`: everything stays in SI.

### FluidX3D

Imperative, and compiled. There is no input file — you write `main_setup()` in
`src/setup.cpp`, set compile-time flags in `src/defines.hpp`, and build.

```mermaid
sequenceDiagram
    participant C as WindSimulationComponent
    participant P as FluidX3dProvider
    participant PL as FluidX3dPlanner
    participant E as FluidX3dSetupEmitter
    participant B as FluidX3dBuilder
    participant R as FluidX3dResultSource

    C->>P: WriteCase(setup)
    P->>PL: Plan(intent)
    Note over PL: cell size coarsened until the lattice<br/>fits the memory budget; dt and tau<br/>follow from dx and the target u_lattice
    PL-->>P: DiscretizationPlan + warnings
    P->>E: Emit(intent, plan, boundaries)
    Note over E: geometry → STL in lattice coordinates<br/>main_setup() → setup.cpp<br/>feature set → defines.hpp<br/>placement → aerogh-case.ini
    E-->>P: CaseArtifacts + fingerprint
    C->>P: Mesh(...)  →  Prepare
    P->>B: build unless a binary with this fingerprint exists
    B-->>P: MeshHandle (lattice committed)
    C->>P: Solve(...)
    Note over P: run loop exports VTK at the snapshot<br/>interval and logs a bulk-velocity<br/>metric for stationarity
    C->>P: ReadField("U")
    P->>R: read + time-average the post-washout frames
    R-->>C: FieldResult (FidelityTier.Preview, Averaging.TimeMean)
```

Builds are cached on a fingerprint of the generated sources and the defines set, because
each feature combination needs its own binary and a recompile is minutes rather than
seconds. `aerogh-case.ini` records the lattice placement next to the case: results come back
as bare cell arrays, and the component that reads them holds nothing but a directory.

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
```

## Repository layout

```mermaid
flowchart TB
    root["AeroGH/"]

    root --> sln["AeroGH.sln / AeroGH.csproj<br/>net7.0-windows, net7.0, net48"]
    root --> info["AeroGHInfo.cs (GH_AssemblyInfo)"]
    root --> guide["ARCHITECTURE.md, COMPONENT_GUIDE.md,<br/>WORKFLOWS.md, ICON_GUIDE.md"]

    root --> coredir["Core/"]
    coredir --> coremodel["Core/Model/ — intent, plan, scaling,<br/>results, settings"]
    coredir --> coreinfra["Base classes, enums, registry,<br/>boundary resolver, capabilities,<br/>field vocabulary, diagnostics"]

    root --> goodir["Goo/ — AeroGoo.cs, AeroParams.cs"]

    root --> engdir["Engines/"]
    engdir --> common["Engines/Common/ — StlWriter,<br/>ProcessRunner, EngineSettingsStore"]
    engdir --> ofdir["Engines/OpenFoam/"]
    engdir --> fxdir["Engines/FluidX3D/"]

    root --> compdir["Components/"]
    compdir --> c1["Geometry, Boundary, Meshing, Solver"]
    compdir --> c2["Buoyancy, Results, Visualization,<br/>Climate, Utilities"]

    root --> testdir["Tests/"]
    testdir --> golden["Tests/Golden/ — headless harness:<br/>OpenFOAM byte-stability baseline,<br/>resolver equivalence, unit checks"]
    testdir --> live["Tests/LiveBench/ — in-Rhino suites<br/>and workflow probes"]
```

## Testing

Two harnesses, because they answer different questions.

`Tests/Golden/Check-Golden.ps1` runs headlessly in a couple of seconds and gates every
change:

- **Golden baseline.** The OpenFOAM case text for four representative setups, diffed
  byte-for-byte against a committed tree. The intent layer is meant to change how a case is
  *described*, not what OpenFOAM is finally told, so any difference is either a bug or a
  deliberate change that needs re-blessing with `-Update`.
- **Resolver equivalence.** The neutral `BoundaryResolver` against the patch-assignment
  algorithm it was lifted out of, swept across 24 wind directions × oriented/aligned domains
  × tagged/untagged conditions.
- **Unit checks.** The pure functions: lattice scaling arithmetic and its stability
  warnings, boundary region placement, lattice ↔ world mapping, big-endian VTK decode and
  trilinear sampling, the `defines.hpp` patcher, case-metadata round-tripping, and that what
  the canvas sets reaches both engines.

`Tests/LiveBench/` runs inside Rhino and covers what needs a real host: component wiring,
async behaviour, and whole definitions solved end to end. `Build-Suites.ps1` generates the
`W*` suites from a shared reflection harness.

## Design constraints

- **Single self-contained assembly.** Runtime NuGet dependencies would break Grasshopper's
  COFF hot-reload loop, so `Grasshopper` is referenced with `ExcludeAssets="runtime"` and no
  third-party runtime packages are shipped.
- **The intent layer is the contract.** Components consume and emit `Core.Model` types only.
  `Core/` is no longer frozen — it evolves as engines reveal what the neutral vocabulary is
  missing — but it must stay free of engine-specific concepts. If a type mentions
  `snappyHexMesh` or `TYPE_S`, it is in the wrong place.
- **No generated GUIDs.** Component and param GUIDs come from `GuidRegistry` so definitions
  keep resolving across releases. What breaks a definition is renaming or removing a *named
  input*, so new inputs land as `InputTier.Optional`.
- **Physics gaps are stated, not hidden.** An engine that cannot honour part of a case says
  so through `EngineCapabilities.Explain` before it runs, rather than producing a plausible
  wrong number.
- **Engines stay behind a process boundary.** Providers shell out to CLI tools rather than
  linking native solver libraries, which keeps the `.gha` portable.
- **Engines are not bundled.** OpenFOAM needs WSL or blueCFD-Core; FluidX3D needs an OpenCL
  runtime, a C++ toolchain and a local source tree. `InstallEnginesComponent` detects both
  and reports install guidance.

## Current status

| Area | State |
| --- | --- |
| Ribbon panels | 9 |
| Components | 43 (26 implemented, 17 scaffolded stubs) |
| Goo / param pairs | 9 |
| Registered engines | 2 — OpenFOAM (validated), FluidX3D (preview); OpenLB and FFD are enum-only |
| Icons | embedded and resolved through `AeroIcons` |
| Tests | headless golden + unit gate (156 checks), in-Rhino LiveBench suites W1–W11 |
| CI | none |
