using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class ProbePointsComponent : AeroComponentBase
    {
        public ProbePointsComponent()
            : base("Probe Points", "Probe",
                   "Sample a CFD field at arbitrary probe locations.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved case handle.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddPoint("Points", "P", "Probe locations.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddText("Field", "F",
                           "Field to sample: U (velocity), p (kinematic pressure), k, omega, nut, T.",
                           InputTier.Optional, "U");
            inputs.AddNumber("Time", "T",
                             "Time or iteration to read. Empty reads the latest written time.",
                             InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddNumber("Values", "V", "Scalar values or vector magnitudes.",
                              InputTier.Primary, GH_ParamAccess.list);
            outputs.AddVector("Vectors", "Vec", "Vector values (empty for scalar fields).",
                              InputTier.Optional, GH_ParamAccess.list);
            outputs.AddPoint("Points", "P",
                             "The probe locations, in the same order as the values.",
                             InputTier.Optional, GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var haveCase = RequireInput("Case");
            var havePoints = RequireInput("Points");
            if (!haveCase || !havePoints)
                return;

            GH_CaseHandle caseGoo = null;
            if (!GetData(da, "Case", ref caseGoo) || caseGoo?.Value == null)
            {
                ReportUnusableInput("Case", "Case could not be read. Connect the Case output of a solver component.");
                return;
            }

            var probePoints = new List<Point3d>();
            GetDataList(da, "Points", probePoints);
            if (probePoints.Count == 0)
            {
                ReportUnusableInput("Points", "Points contained no valid locations to sample.");
                return;
            }

            var caseHandle = caseGoo.Value;
            var fieldName = ResultsHelpers.ReadOptionalField(this, da, "Field", "U");

            if (!ResultsHelpers.TryResolveProvider(caseHandle, this, out var provider))
                return;

            double? time = null;
            var requestedTime = 0.0;
            if (GetData(da, "Time", ref requestedTime))
                time = requestedTime;

            try
            {
                var field = provider.ReadField(caseHandle, fieldName, time, probePoints);
                if (field == null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Probe read returned no data.");
                    return;
                }

                foreach (var warning in field.Warnings)
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, warning);

                SetDataList(da, "Values", ResultsHelpers.ExtractValues(field));
                SetDataList(da, "Vectors", field.Vectors);
                SetDataList(da, "Points", field.Points);

                Message = $"{fieldName} @ {field.Time:0.###}";
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex, caseHandle.Engine);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Probe");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ProbePoints);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
