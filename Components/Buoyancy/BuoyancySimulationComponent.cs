using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Buoyancy
{
    public class BuoyancySimulationComponent : AeroComponentBase
    {
        public BuoyancySimulationComponent()
            : base("Buoyancy Simulation", "Buoyancy",
                   "Run a buoyancy-driven thermal CFD case.",
                   AeroCategories.Buoyancy) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Mesh", "M", "Meshed case handle.",
                            () => new Param_MeshHandle(), InputTier.Primary);
            inputs.AddParam("Thermal Boundaries", "BC", "Thermal boundary conditions.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Gravity", "g", "Gravity magnitude (m/s²).",
                             InputTier.Optional, 9.81);
            inputs.AddNumber("T_ref K", "Tref", "Reference temperature in Kelvin.",
                             InputTier.Optional, 293.15);
            inputs.AddNumber("Beta", "Beta", "Thermal expansion coefficient (1/K).",
                             InputTier.Optional, 3.43e-3);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_CaseHandle(), "Case", "Case",
                                  "Buoyancy case handle.", GH_ParamAccess.item);
            pManager.AddTextParameter("Status", "S", "Solve status summary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Buoyancy");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.BuoyancySimulation);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
