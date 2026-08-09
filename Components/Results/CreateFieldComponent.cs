using System;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class CreateFieldComponent : AeroComponentBase
    {
        public CreateFieldComponent()
            : base("Create Field", "CreateField",
                   "Create a sampled CFD field from a solved case.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved case handle.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddText("FieldName", "FN",
                "Name of the result variable to read (e.g. U, p, T). " +
                "Use Case Inspector to list Field Names. Defaults to U.",
                InputTier.Optional, "U");
            inputs.AddNumber("Timestamp", "Ts",
                "Simulation time snapshot (seconds). Must match a written time folder on the case " +
                "(see Case Inspector → Timestamps). Leave empty to read the latest available time.",
                InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Field", "F", "Sampled field result.",
                             () => new Param_FieldResult(), OutputTier.Primary);
            outputs.AddPoint("Points", "P", "Sample locations.",
                             OutputTier.Optional, GH_ParamAccess.list);
            outputs.AddNumber("Values", "V", "Scalar values or vector magnitudes.",
                              OutputTier.Optional, GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            GH_CaseHandle caseGoo = null;
            if (!GetData(da, "Case", ref caseGoo) || caseGoo?.Value == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Case input is required.");
                return;
            }

            var caseHandle = caseGoo.Value;
            var fieldName = ResultsHelpers.ReadOptionalField(this, da, "FieldName", "U");
            var timestamp = ResultsHelpers.ReadOptionalTime(this, da, "Timestamp", caseHandle);

            if (!ResultsHelpers.TryResolveProvider(caseHandle, this, out var provider))
                return;

            try
            {
                var field = provider.ReadField(caseHandle, fieldName, timestamp, null);
                if (field == null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Field read returned no data.");
                    return;
                }

                field.Source = caseHandle;
                SetData(da, "Field", new GH_FieldResult(field));
                SetDataList(da, "Points", field.Points);
                SetDataList(da, "Values", ResultsHelpers.ExtractValues(field));
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex, caseHandle.Engine);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.CreateField);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
