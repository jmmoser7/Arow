using System;
using System.Drawing;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Goo
{
    // ---- Value wrappers (GH_Goo) -------------------------------------------

    public sealed class GH_AeroDomain : AeroGoo<AeroDomain>
    {
        public GH_AeroDomain() { }
        public GH_AeroDomain(AeroDomain v) : base(v) { }
    }

    public sealed class GH_BoundaryCondition : AeroGoo<BoundaryCondition>
    {
        public GH_BoundaryCondition() { }
        public GH_BoundaryCondition(BoundaryCondition v) : base(v) { }
    }

    public sealed class GH_MeshHandle : AeroGoo<MeshHandle>
    {
        public GH_MeshHandle() { }
        public GH_MeshHandle(MeshHandle v) : base(v) { }
    }

    public sealed class GH_SolverConfig : AeroGoo<SolverConfig>
    {
        public GH_SolverConfig() { }
        public GH_SolverConfig(SolverConfig v) : base(v) { }
    }

    public sealed class GH_RunConfig : AeroGoo<RunConfig>
    {
        public GH_RunConfig() { }
        public GH_RunConfig(RunConfig v) : base(v) { }
    }

    public sealed class GH_CaseHandle : AeroGoo<CaseHandle>
    {
        public GH_CaseHandle() { }
        public GH_CaseHandle(CaseHandle v) : base(v) { }
    }

    public sealed class GH_FieldResult : AeroGoo<FieldResult>
    {
        public GH_FieldResult() { }
        public GH_FieldResult(FieldResult v) : base(v) { }
    }

    public sealed class GH_AeroSettings : AeroGoo<AeroSettings>
    {
        public GH_AeroSettings() { }
        public GH_AeroSettings(AeroSettings v) : base(v) { }
    }

    public sealed class GH_Residuals : AeroGoo<Residuals>
    {
        public GH_Residuals() { }
        public GH_Residuals(Residuals v) : base(v) { }
    }

    // ---- Typed parameters (GH_Param) ---------------------------------------
    // Hidden from the ribbon (Exposure.hidden); used only as component ports.

    public sealed class Param_AeroDomain : GH_Param<GH_AeroDomain>
    {
        public Param_AeroDomain()
            : base("Domain", "Domain", "An AeroGH CFD domain.", AeroCategories.Tab, AeroCategories.Geometry, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamAeroDomain);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_BoundaryCondition : GH_Param<GH_BoundaryCondition>
    {
        public Param_BoundaryCondition()
            : base("Boundary", "BC", "An AeroGH boundary condition.", AeroCategories.Tab, AeroCategories.Boundary, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamBoundaryCondition);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_MeshHandle : GH_Param<GH_MeshHandle>
    {
        public Param_MeshHandle()
            : base("Mesh", "Mesh", "An AeroGH mesh handle.", AeroCategories.Tab, AeroCategories.Meshing, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamMeshHandle);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_SolverConfig : GH_Param<GH_SolverConfig>
    {
        public Param_SolverConfig()
            : base("Solver", "Solver", "An AeroGH solver configuration.", AeroCategories.Tab, AeroCategories.Solver, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamSolverConfig);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_RunConfig : GH_Param<GH_RunConfig>
    {
        public Param_RunConfig()
            : base("Run", "Run", "An AeroGH run configuration.", AeroCategories.Tab, AeroCategories.Solver, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamRunConfig);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_CaseHandle : GH_Param<GH_CaseHandle>
    {
        public Param_CaseHandle()
            : base("Case", "Case", "An AeroGH solver case handle.", AeroCategories.Tab, AeroCategories.Solver, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamCaseHandle);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_FieldResult : GH_Param<GH_FieldResult>
    {
        public Param_FieldResult()
            : base("Field", "Field", "An AeroGH sampled field result.", AeroCategories.Tab, AeroCategories.Results, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamFieldResult);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_AeroSettings : GH_Param<GH_AeroSettings>
    {
        public Param_AeroSettings()
            : base("Settings", "Settings", "An AeroGH advanced settings object.", AeroCategories.Tab, AeroCategories.Utilities, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamAeroSettings);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }

    public sealed class Param_Residuals : GH_Param<GH_Residuals>
    {
        public Param_Residuals()
            : base("Residuals", "Res", "An AeroGH residual/convergence history.", AeroCategories.Tab, AeroCategories.Results, GH_ParamAccess.item) { }
        public override Guid ComponentGuid => new Guid(GuidRegistry.ParamResiduals);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
        protected override Bitmap Icon => null;
    }
}
