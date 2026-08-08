using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class CloudRunnerComponent : AeroComponentBase
    {
        public CloudRunnerComponent()
            : base("Cloud / Cluster Runner", "CloudRun",
                   "Submit a case to a remote cloud or cluster endpoint.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Case to submit.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddText("Endpoint", "URL", "Remote API or cluster endpoint URL.",
                           InputTier.Optional);
            inputs.AddText("Credentials", "Auth", "Authentication token or credentials.",
                           InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_CaseHandle(), "Remote Results", "Remote",
                                  "Remote case handle with results.", GH_ParamAccess.item);
            pManager.AddTextParameter("Status", "S", "Submission status.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("CloudRun");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.CloudRunner);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
