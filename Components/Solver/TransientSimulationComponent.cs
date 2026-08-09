using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class TransientSimulationComponent : AeroComponentBase
    {
        public TransientSimulationComponent()
            : base("Transient Simulation", "Transient",
                   "Run a transient wind or ventilation simulation.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Mesh", "M", "Meshed case handle.",
                            () => new Param_MeshHandle(), InputTier.Primary);
            inputs.AddParam("Boundary Condition", "BC", "Boundary conditions.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list)
                .FormerNames = new[] { "Boundaries" };
            inputs.AddGeneric("Time Settings", "Time", "Transient time-stepping settings.",
                              InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_CaseHandle(), "Case", "Case",
                                  "Transient case handle.", GH_ParamAccess.item);
            pManager.AddTextParameter("Status", "S", "Solve status.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => StubIcon("Transient");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.TransientSimulation);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
