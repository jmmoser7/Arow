using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Climate
{
    public class UtciOutdoorComfortComponent : AeroComponentBase
    {
        public UtciOutdoorComfortComponent()
            : base("UTCI / Outdoor Comfort", "UTCI",
                   "Compute Universal Thermal Climate Index from wind and radiation inputs.",
                   AeroCategories.Climate) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Wind Results", "Wind", "Sampled wind velocity field.",
                            () => new Param_FieldResult(), InputTier.Primary);
            inputs.AddText("MRT or EPW", "MRT", "Mean radiant temperature or EPW file path.",
                           InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddMeshParameter("UTCI Map", "Map", "Coloured UTCI mesh.", GH_ParamAccess.item);
            pManager.AddTextParameter("Ratings", "Rate", "UTCI comfort ratings.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("UTCI");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.UtciOutdoorComfort);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
