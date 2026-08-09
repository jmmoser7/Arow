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
            inputs.AddText("Field Name", "FN", "Field name to sample.", InputTier.Optional, "U");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Values", "V", "Scalar values or vector magnitudes.", GH_ParamAccess.list);
            pManager.AddVectorParameter("Vectors", "Vec", "Vector values (empty for scalar fields).", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            GH_CaseHandle caseGoo = null;
            if (!GetData(da, "Case", ref caseGoo) || caseGoo?.Value == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Case input is required.");
                return;
            }

            var probePoints = new List<Point3d>();
            if (!GetDataList(da, "Points", probePoints) || probePoints.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "At least one probe point is required.");
                return;
            }

            var caseHandle = caseGoo.Value;
            var fieldName = ResultsHelpers.ReadOptionalFieldName(this, da, "Field Name", "U");

            if (!ResultsHelpers.TryResolveProvider(caseHandle, this, out var provider))
                return;

            try
            {
                var field = provider.ReadField(caseHandle, fieldName, null, probePoints);
                if (field == null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Probe read returned no data.");
                    return;
                }

                da.SetDataList(0, ResultsHelpers.ExtractValues(field));
                da.SetDataList(1, field.Vectors);
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex, caseHandle.Engine);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ProbePoints);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
