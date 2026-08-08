using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Buoyancy
{
    public class ThermalCouplingComponent : AeroComponentBase
    {
        public ThermalCouplingComponent()
            : base("Thermal Coupling", "ThermCouple",
                   "Couple a wind case with thermal buoyancy sources.",
                   AeroCategories.Buoyancy) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Wind Case", "Case", "Existing wind simulation case.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddParam("Thermal Sources", "TS", "Thermal boundary/source conditions.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_SolverConfig(), "Coupled Config", "Cfg",
                                  "Coupled wind-thermal solver configuration.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("ThermCouple");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ThermalCoupling);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
