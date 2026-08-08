using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class LoadResultsComponent : AeroComponentBase
    {
        public LoadResultsComponent()
            : base("Load Results", "LoadRes",
                   "Read a CFD field from a solved case at a given time.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved case handle.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddText("Field", "F", "Field name (e.g. U, p, T).",
                           InputTier.Primary, "U");
            inputs.AddNumber("Time", "T", "Time directory to read (default: latest).",
                             InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_FieldResult(), "Field", "F", "Sampled field result.", GH_ParamAccess.item);
            pManager.AddPointParameter("Points", "P", "Sample locations.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Values", "V", "Scalar values or vector magnitudes.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Case"))
                return;

            GH_CaseHandle caseGoo = null;
            if (!GetData(da, "Case", ref caseGoo) || caseGoo?.Value == null)
            {
                ReportUnusableInput("Case", "Case could not be read. Connect the Case output of a solver component.");
                return;
            }

            var caseHandle = caseGoo.Value;
            var fieldName = ResultsHelpers.ReadOptionalField(this, da, "Field", "U");
            double? time = ResultsHelpers.ReadOptionalTime(this, da, "Time", caseHandle);

            if (!ResultsHelpers.TryResolveProvider(caseHandle, this, out var provider))
                return;

            try
            {
                var field = provider.ReadField(caseHandle, fieldName, time, null);
                if (field == null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Field read returned no data.");
                    return;
                }

                field.Source = caseHandle;
                da.SetData(0, new GH_FieldResult(field));
                da.SetDataList(1, field.Points);
                da.SetDataList(2, ResultsHelpers.ExtractValues(field));
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex, caseHandle.Engine);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("LoadRes");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.LoadResults);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
