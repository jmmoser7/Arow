using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Climate
{
    public class PedestrianWindComfortComponent : AeroComponentBase
    {
        public PedestrianWindComfortComponent()
            : base("Pedestrian Wind Comfort", "PedComfort",
                   "Classify pedestrian wind comfort from CFD results.",
                   AeroCategories.Climate) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Results", "Res", "Sampled wind field results.",
                            () => new Param_FieldResult(), InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Wind Stats", "Stats", "Optional wind statistics (e.g. from EPW).",
                             InputTier.Optional, null, GH_ParamAccess.list);
            inputs.AddText("Criterion", "Crit", "Comfort standard: Lawson, NEN, or Davenport.",
                           InputTier.Optional, "Lawson");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddMeshParameter("Comfort Map", "Map", "Coloured comfort classification mesh.",
                                      GH_ParamAccess.item);
            pManager.AddTextParameter("Categories", "Cat", "Comfort category labels.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("PedComfort");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.PedestrianWindComfort);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
