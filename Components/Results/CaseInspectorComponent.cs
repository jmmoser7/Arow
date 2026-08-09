using System;
using System.Globalization;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class CaseInspectorComponent : AeroComponentBase
    {
        public CaseInspectorComponent()
            : base("Case Inspector", "CaseInspect",
                   "Deconstruct a case handle into available fields, timestamps, and metadata.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Case handle to inspect.",
                            () => new Param_CaseHandle(), InputTier.Primary);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddText("Field Names", "Fields",
                "Result variable names available to read (feed into Create Field → FieldName).",
                OutputTier.Primary, GH_ParamAccess.list);
            outputs.AddNumber("Timestamps", "Times",
                "Written simulation time snapshots in seconds (feed into Create Field → Timestamp).",
                OutputTier.Primary, GH_ParamAccess.list);
            outputs.AddNumber("Latest Timestamp", "Latest",
                "Most recently written time snapshot (seconds).",
                OutputTier.Primary);

            outputs.AddText("Name", "Name", "Friendly case name.", OutputTier.Optional);
            outputs.AddText("Directory", "Dir", "Root case directory on disk.", OutputTier.Optional);
            outputs.AddText("Engine", "Eng", "Solver engine that owns this case.", OutputTier.Optional);
            outputs.AddText("Study", "Study", "Study type (e.g. SteadyWind).", OutputTier.Optional);
            outputs.AddBoolean("Solved", "Solved", "True when the case has at least one written result.",
                               OutputTier.Optional);
            outputs.AddText("Last Run", "Run", "UTC timestamp of the last solve, if known.",
                            OutputTier.Optional);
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
            ResultsHelpers.RefreshCaseMetadata(caseHandle);

            if (caseHandle.AvailableFields.Count == 0 && caseHandle.Times.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "No time folders or fields found on this case yet.");
            }

            SetDataList(da, "Field Names", caseHandle.AvailableFields);
            SetDataList(da, "Timestamps", caseHandle.Times);
            SetData(da, "Latest Timestamp", caseHandle.LatestTime);

            SetData(da, "Name", caseHandle.Name ?? string.Empty);
            SetData(da, "Directory", caseHandle.Directory ?? string.Empty);
            SetData(da, "Engine", caseHandle.Engine.ToString());
            SetData(da, "Study", caseHandle.Study.ToString());
            SetData(da, "Solved", caseHandle.Solved);
            SetData(da, "Last Run",
                caseHandle.LastRun.HasValue
                    ? caseHandle.LastRun.Value.ToString("u", CultureInfo.InvariantCulture)
                    : string.Empty);
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.CaseInspector);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
