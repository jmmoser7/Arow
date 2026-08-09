# AeroGH Component Authoring Guide (frozen contract)

This is the contract every component must build against. The foundation in `Core/` and
`Goo/` is **frozen** — do not modify it. Build your components on top of it.

## Golden rules
1. Every component inherits `AeroGH.Core.AeroComponentBase` (sync) or
   `AeroGH.Core.AeroAsyncComponentBase` (long engine runs).
2. Never generate GUIDs. Use a constant from `AeroGH.Core.GuidRegistry`.
3. Category is always `AeroCategories.Tab`; subcategory is one of the `AeroCategories.*`
   panel constants (passed via the base constructor's `subCategory` argument).
4. Declare inputs in `RegisterAeroInputs(AeroInputs inputs)` and tag each as
   `InputTier.Primary` (always shown) or `InputTier.Optional` (hidden behind the
   right-click "Show inputs" menu). Keep Primary inputs to the minimum (ideally 1-3).
5. Outputs: either declare collapsible outputs in `RegisterAeroOutputs(AeroOutputs outputs)`
   with `OutputTier.Primary` / `OutputTier.Optional` (right-click "Show outputs"), or
   keep always-visible outputs in `RegisterStandardOutputs(GH_OutputParamManager pManager)`.
6. Read inputs **by name** with `GetData`/`GetDataList`, and write collapsible outputs
   **by name** with `SetData`/`SetDataList` (indices shift when optional params are hidden).
   Never use raw integer indices for collapsible params.
7. Consume/emit only the frozen `Core.Model` types and `Goo` wrappers. Resolve engines
   through `SolverRegistry`, never by referencing a concrete provider.
8. Wrap risky work in try/catch and report via `AeroDiagnostics.Translate(...)`. For
   stubs, call `ReportStub()` in the solve body.
9. Only touch files inside YOUR assigned folder. Do not edit `.csproj`, `Core/`, `Goo/`,
   or another workstream's folder. Icons can be `null` for now.

## Frozen types (in `AeroGH.Core` / `AeroGH.Core.Model`)
- Engines/enums: `SolverEngine`, `StudyType`, `DomainKind`, `BoundaryKind`,
  `TurbulenceModel`, `ThermalBoundaryMode`, `FieldKind`, `ComfortCriterion`,
  `InputTier`, `OutputTier`, `ConvergenceVerdict`.
- Data: `AeroDomain`, `BoundaryCondition`, `MeshSpec` + `RefinementRegion` + `MeshHandle`,
  `SolverConfig`, `RunConfig`, `CaseHandle`, `FieldResult`, `Residuals`, `AeroSettings`.
- Abstraction: `ISolverProvider`, `CaseSetup`, `SolverCapabilities`, `IProgressSink`,
  `ISolveMonitor`, `SolverRegistry`, `AeroDiagnostics` / `AeroError`.
- Goo/params: `GH_AeroDomain`/`Param_AeroDomain`, `GH_BoundaryCondition`/`Param_BoundaryCondition`,
  `GH_MeshHandle`/`Param_MeshHandle`, `GH_SolverConfig`/`Param_SolverConfig`,
  `GH_RunConfig`/`Param_RunConfig`, `GH_CaseHandle`/`Param_CaseHandle`,
  `GH_FieldResult`/`Param_FieldResult`, `GH_AeroSettings`/`Param_AeroSettings`,
  `GH_Residuals`/`Param_Residuals` (all in `AeroGH.Goo`).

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

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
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
    protected override void RegisterStandardOutputs(GH_OutputParamManager p) { /* case, residuals */ }
    protected override AeroWorker CreateWorker() => new WindWorker();
    public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindSimulation);

    private class WindWorker : AeroWorker
    {
        public override void GetData(IGH_DataAccess da, AeroComponentBase parent) { /* parent.GetData(...) */ }
        public override void DoWork(System.Action<double,string> report, System.Threading.CancellationToken token)
        {
            var provider = SolverRegistry.Get(SolverEngine.OpenFoam);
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
