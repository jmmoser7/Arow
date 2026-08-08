using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class ConvergenceInspectorComponent : AeroComponentBase
    {
        public ConvergenceInspectorComponent()
            : base("Convergence Inspector", "ConvInspect",
                   "Inspect solver residual history and convergence verdict.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Residuals", "Res", "Residual/convergence history.",
                            () => new Param_Residuals(), InputTier.Primary);
            inputs.AddParam("Case", "Case", "Optional case handle (residuals not yet wired).",
                            () => new Param_CaseHandle(), InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Residual Curves", "RC", "Per-field residual series.", GH_ParamAccess.tree);
            pManager.AddBooleanParameter("Converged", "C", "True when fully converged.", GH_ParamAccess.item);
            pManager.AddTextParameter("Verdict", "V", "Plain-language convergence summary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!InputIsSupplied("Residuals") && !InputIsSupplied("Case"))
            {
                RequireInput("Residuals");
                return;
            }

            GH_Residuals resGoo = null;
            var hasResiduals = GetData(da, "Residuals", ref resGoo) && resGoo?.Value != null;

            if (!hasResiduals)
            {
                GH_CaseHandle caseGoo = null;
                if (GetData(da, "Case", ref caseGoo) && caseGoo?.Value != null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                        "Case-only residual loading is not yet available; connect a Residuals input.");
                    ReportStub();
                    return;
                }

                ReportUnusableInput("Residuals",
                    "Residuals could not be read. Connect the Residuals output of a solver component.");
                return;
            }

            var residuals = resGoo.Value;
            var tree = new GH_Structure<GH_Number>();
            var pathIndex = 0;

            foreach (var kv in residuals.Series)
            {
                var path = new GH_Path(pathIndex++);
                foreach (var value in kv.Value)
                    tree.Append(new GH_Number(value), path);
            }

            var verdict = residuals.Verdict;
            var converged = verdict == ConvergenceVerdict.Converged;
            var text = ResultsHelpers.VerdictText(verdict, residuals);

            da.SetDataTree(0, tree);
            da.SetData(1, converged);
            da.SetData(2, text);
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("ConvInspect");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ConvergenceInspector);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
