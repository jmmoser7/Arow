using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Components.Utilities
{
    public class DiagnosticsComponent : AeroComponentBase
    {
        public DiagnosticsComponent()
            : base("Diagnostics", "Diag",
                   "Translate engine log output into actionable guidance.",
                   AeroCategories.Utilities) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddText("Log Text", "Log", "Raw engine log or error output.", InputTier.Primary);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Summary", "Sum", "Plain-language error summary.", GH_ParamAccess.item);
            pManager.AddTextParameter("Suggestions", "Fix", "Suggested remediation steps.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Log Text"))
                return;

            string logText = null;
            if (!GetData(da, "Log Text", ref logText))
            {
                ReportUnusableInput("Log Text", "Log Text could not be read as text.");
                return;
            }

            var diagnosis = AeroDiagnostics.Translate(logText);
            da.SetData(0, diagnosis.Summary);
            da.SetDataList(1, diagnosis.Suggestions);
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Diag");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.Diagnostics);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
