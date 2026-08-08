using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Utilities
{
    public class ExportToParaViewComponent : AeroComponentBase
    {
        public ExportToParaViewComponent()
            : base("Export to ParaView", "ParaView",
                   "Export a solved case for visualization in ParaView.",
                   AeroCategories.Utilities) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved case to export.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddBoolean("Open", "Open", "Open ParaView after export.", InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Status", "S", "Export status summary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("ParaView");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ExportToParaView);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
