using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Buoyancy
{
    public class StackPlumeSetupComponent : AeroComponentBase
    {
        public StackPlumeSetupComponent()
            : base("Stack / Plume Setup", "StackPlume",
                   "Configure stack-effect and plume buoyancy sources.",
                   AeroCategories.Buoyancy) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Heat Sources", "HS", "Heat-source geometry.",
                               InputTier.Primary, GH_ParamAccess.list);
            inputs.AddParam("Openings", "Open", "Vent/opening boundary conditions.",
                            () => new Param_BoundaryCondition(), InputTier.Optional, GH_ParamAccess.list);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_SolverConfig(), "Solver", "Solver",
                                  "Buoyancy solver configuration.", GH_ParamAccess.item);
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundaries", "BC",
                                  "Assembled boundary conditions.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("StackPlume");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.StackPlumeSetup);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
