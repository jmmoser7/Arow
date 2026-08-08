using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Buoyancy
{
    public class VentilationMetricsComponent : AeroComponentBase
    {
        public VentilationMetricsComponent()
            : base("Ventilation Metrics", "VentMetrics",
                   "Compute ACH, flow rates, and age of air from a solved case.",
                   AeroCategories.Buoyancy) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved ventilation case.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddParam("Openings", "Open", "Opening boundary conditions.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("ACH", "ACH", "Air changes per hour.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Flow Rates", "Q", "Volumetric flow rates (m³/s).", GH_ParamAccess.list);
            pManager.AddNumberParameter("Age of Air", "AoA", "Mean age of air (s).", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("VentMetrics");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.VentilationMetrics);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
