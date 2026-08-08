using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Components.Climate
{
    public class WindRoseClusterComponent : AeroComponentBase
    {
        public WindRoseClusterComponent()
            : base("Wind Rose Cluster", "RoseCluster",
                   "Cluster wind rose sectors into representative directions.",
                   AeroCategories.Climate) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddNumber("Wind Stats", "Stats", "Directional wind statistics or frequencies.",
                             InputTier.Primary, access: GH_ParamAccess.list);
            inputs.AddInteger("N Directions", "N", "Number of representative directions.",
                              InputTier.Optional, 8);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Representative Directions", "Dir",
                                        "Clustered wind directions (degrees).", GH_ParamAccess.list);
            pManager.AddNumberParameter("Weights", "W", "Relative weight per direction.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("RoseCluster");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindRoseCluster);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
