# AeroGH Component Authoring Guide

This is the contract every component builds against: the engine-neutral types in `Core/` and
the typed wires in `Goo/`. `Core/` is not frozen — it grows as engines reveal what the
neutral vocabulary is missing — but it must stay free of engine-specific concepts, and
changing it means re-running the golden gate (see [ARCHITECTURE.md](ARCHITECTURE.md)).

## Golden rules
1. Every component inherits `AeroGH.Core.AeroComponentBase` (sync) or
   `AeroGH.Core.AeroAsyncComponentBase` (long engine runs). Exception: dropdown
   pickers under `00 | Lists` subclass `Grasshopper.Kernel.Special.GH_ValueList`
   via `AeroGH.Components.ValueLists.AeroValueList` — they are not solve components.
2. Never generate GUIDs. Use a constant from `AeroGH.Core.GuidRegistry`.
3. Category is always `AeroCategories.Tab`; subcategory is one of the `AeroCategories.*`
   panel constants (passed via the base constructor's `subCategory` argument).
4. Declare inputs in `RegisterAeroInputs(AeroInputs inputs)` and tag each as
   `InputTier.Primary` (always shown) or `InputTier.Optional` (hidden behind the
   right-click "Show inputs" menu). Keep Primary inputs to the minimum (ideally 1-3).
5. Outputs use the normal `RegisterOutputParams(GH_OutputParamManager pManager)`.
6. Read inputs **by name** with `GetData`/`GetDataList` (indices shift when optional
   inputs are hidden). Never use raw integer indices for inputs.
7. Consume and emit only `Core.Model` types and `Goo` wrappers. Resolve engines through
   `SolverRegistry`, never by referencing a concrete provider — and never branch on
   `SolverEngine` to decide behaviour. If a component needs to know what an engine will not
   do, ask `provider.Capabilities.Explain(intent)` and surface the notes.
8. Wrap risky work in try/catch and report via `AeroDiagnostics.Translate(...)`. For
   stubs, call `ReportStub()` in the solve body.
9. Adding a named input is safe. Renaming one needs `AeroInputDef.FormerNames` so wired
   parameters migrate on load; removing one drops unwired copies and leaves wired orphans.
   New inputs land as `InputTier.Optional` with a default that reproduces the old behaviour.

## Value lists (`00 | Lists`)
Discrete string choices (engine, turbulence, field name, boundary type, …) live as
custom `GH_ValueList` subclasses in `Components/ValueLists/`. They emit the exact
strings existing parsers already accept and wire into free-text inputs. Prefer adding
a new list there over inventing a parallel vocabulary on a component.

## Types you build against (in `AeroGH.Core` / `AeroGH.Core.Model`)
- Enums: `SolverEngine`, `StudyType`, `SteadyStrategy`, `DomainKind`, `BoundaryKind`,
  `TurbulenceModel`, `ThermalBoundaryMode`, `FieldKind`, `CanonicalField`, `FieldAveraging`,
  `FidelityTier`, `RegionKind`, `DomainFace`, `DiscretizationStrategy`, `ComfortCriterion`,
  `InputTier`, `ConvergenceVerdict`.
- Intent: `CaseIntent`, `ResolutionIntent`, `FluidProperties`, `StudyIntent`,
  `OutputRequest`, `AeroDomain`, `BoundaryCondition`, `RefinementRegion`, `AeroSettings`.
- Plan and results: `DiscretizationPlan`, `Scaling`, `MeshHandle`, `CaseHandle`,
  `FieldResult`, `RunTelemetry`, `Residuals`.
- Wire shapes: `SolverConfig`, `RunConfig`, `MeshSpec`, `CaseSetup`. These are what the
  canvas passes around; `CaseSetup.ToIntent()` converts to the neutral form that engines
  consume.
- Abstraction: `ISolverProvider`, `SolverRegistry`, `EngineCapabilities`,
  `BoundaryResolver` / `BoundaryLayout`, `IFieldVocabulary`, `IProgressSink`,
  `ISolveMonitor`, `AeroDiagnostics` / `AeroError`.
- Goo/params: `GH_AeroDomain`/`Param_AeroDomain`, `GH_BoundaryCondition`/`Param_BoundaryCondition`,
  `GH_MeshHandle`/`Param_MeshHandle`, `GH_SolverConfig`/`Param_SolverConfig`,
  `GH_RunConfig`/`Param_RunConfig`, `GH_CaseHandle`/`Param_CaseHandle`,
  `GH_FieldResult`/`Param_FieldResult`, `GH_AeroSettings`/`Param_AeroSettings`,
  `GH_Residuals`/`Param_Residuals` (all in `AeroGH.Goo`).

## Where a knob belongs

A component input is either something every engine can answer, or something one engine
understands. The two go to different places.

| The input is… | Where it goes | Example |
| --- | --- | --- |
| a property of the physical problem | `CaseIntent` / `SolverConfig` | kinematic viscosity, wind speed, roughness |
| a statement of how accurate the answer should be | `ResolutionIntent` | cells across the narrowest building |
| a statement of what question is being asked | `StudyIntent` | steady vs transient, averaging window |
| a compute budget | `RunConfig` | cores, GPU device, iteration ceiling |
| one engine's implementation detail | `AeroSettings` under a schema | snappyHexMesh feature angle, OpenCL device index |

When in doubt: if you cannot describe the input without naming a solver, it belongs in
`AeroSettings`. `SettingsSchema` holds the well-known keys so the writer and whoever
populates the bag cannot drift apart.

## Saying what an engine will not do

A case that asks for something the chosen engine cannot deliver must say so before it runs.
Use `AeroWorker.ReportCapabilityNotes` (or the same severity split on sync components):

```csharp
ReportCapabilityNotes(provider.Capabilities.Explain(setup.ToIntent()), reportLines);
```

- **Warning** — this case asked for something the engine will drop (ABL `z0`, ignored
  refinements, unsupported boundary kinds). Raise a balloon.
- **Info** — permanent engine traits (preview tier, no wall functions, time-averaged
  steady). Put them in the Report / Status / component description. Do **not** raise a
  Warning that fires on every successful solve regardless of inputs.

This is not decoration. A lattice engine silently ignoring a roughness length or a
refinement region still produces a full field of plausible numbers, and finding that out
from the numbers afterwards is much harder than reading it here.

## Reading a custom-typed input
Custom params output a `GH_*` goo. To read e.g. a domain:
```csharp
AeroGH.Goo.GH_AeroDomain domGoo = null;
if (GetData(da, "Domain", ref domGoo) && domGoo?.Value != null)
{
    AeroDomain domain = domGoo.Value;
}
```

## Example: a sync component
```csharp
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Geometry
{
    public class DomainInspectorComponent : AeroComponentBase
    {
        public DomainInspectorComponent()
            : base("Domain Inspector", "DomInspect",
                   "Validate domain sizing and blockage before meshing.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Domain", "D", "CFD domain to inspect.",
                            () => new Param_AeroDomain(), InputTier.Primary);
            inputs.AddGeometry("Geometry", "G", "Buildings/site geometry.",
                               InputTier.Optional, GH_ParamAccess.list);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Blockage", "B", "Frontal blockage ratio.", GH_ParamAccess.item);
            pManager.AddTextParameter("Warnings", "W", "Advisories.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            GH_AeroDomain domGoo = null;
            if (!GetData(da, "Domain", ref domGoo) || domGoo?.Value == null) return;
            var domain = domGoo.Value;
            da.SetData(0, domain.BlockageRatio);
            da.SetDataList(1, domain.Warnings);
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.DomainInspector);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
```

## Example: an async (long-run) component
```csharp
public class WindSimulationComponent : AeroAsyncComponentBase
{
    public WindSimulationComponent()
        : base("Wind Simulation", "Wind", "Run a steady wind case.", AeroCategories.Solver) { }

    protected override void RegisterAeroInputs(AeroInputs inputs) { /* mesh, BCs, solver, run */ }
    protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager p) { /* case, residuals */ }
    protected override AeroWorker CreateWorker() => new WindWorker();
    public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindSimulation);

    private class WindWorker : AeroWorker
    {
        public override void GetData(IGH_DataAccess da, AeroComponentBase parent) { /* parent.GetData(...) */ }
        public override void DoWork(System.Action<double,string> report, System.Threading.CancellationToken token)
        {
            // The engine comes off the wire, never from a constant here.
            var provider = SolverRegistry.Get(solverConfig.Engine);
            // provider.WriteCase / Mesh / Solve using a WorkerSolveMonitor(report, token)
        }
        public override void SetData(IGH_DataAccess da) { /* da.SetData(...) */ }
    }
}
```

## Stub components
For not-yet-implemented components, register correct inputs/outputs and:
```csharp
protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();
```
Set `Exposure => GH_Exposure.primary | GH_Exposure.obscure;` is NOT required; just use `primary`.

## Iterating without restarting Rhino
AeroGH builds to a single self-contained `AeroGH.gha` with no runtime dependency DLLs, which
means Grasshopper's COFF byte-array reload works on it. Use the `GhHotReload` tool (sibling
repo) to get an edit → build → reload loop:

1. Run `GrasshopperDeveloperSettings` in Rhino, tick *"Memory load \*.GHA assemblies using COFF
   byte arrays"*, restart Rhino.
2. Install `GhHotReload.rhp`, then `GhHotReloadConfig` → `AddSource` →
   `bin\Debug\net7.0-windows\AeroGH.gha`.
3. `GhHotReloadStart`, then build with the **"build (hot reload)"** task (`Ctrl+Shift+B`).

**Keep it a single assembly.** Adding a runtime NuGet dependency (one without
`ExcludeAssets="runtime"`) breaks this, because `ReloadMemoryAssemblies()` only reloads the
`.gha` itself.

Breakpoints and COFF reload are mutually exclusive: turn COFF off and use the
*"Attach to Rhino 8"* launch config when you need to debug.
