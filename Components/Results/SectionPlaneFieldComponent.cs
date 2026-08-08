using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class SectionPlaneFieldComponent : AeroComponentBase
    {
        public SectionPlaneFieldComponent()
            : base("Section Plane Field", "SecField",
                   "Sample a field on a planar grid and return a coloured mesh.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved case handle.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddPlane("Plane", "Pln", "Section plane.", InputTier.Primary);
            inputs.AddText("Field", "F", "Field name to sample.", InputTier.Optional, "U");
            inputs.AddInteger("Resolution", "Res", "Grid resolution per axis.", InputTier.Optional, 50);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddMeshParameter("Mesh", "M", "Coloured section mesh.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Values", "V", "Sampled scalar/magnitude values.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var haveCase = RequireInput("Case");
            var havePlane = RequireInput("Plane");
            if (!haveCase || !havePlane)
                return;

            GH_CaseHandle caseGoo = null;
            if (!GetData(da, "Case", ref caseGoo) || caseGoo?.Value == null)
            {
                ReportUnusableInput("Case", "Case could not be read. Connect the Case output of a solver component.");
                return;
            }

            var plane = Plane.WorldXY;
            if (!GetData(da, "Plane", ref plane))
            {
                ReportUnusableInput("Plane", "Plane could not be read as a plane.");
                return;
            }

            var resolution = 50;
            if (InputHasData("Resolution"))
                GetData(da, "Resolution", ref resolution);

            var caseHandle = caseGoo.Value;
            var fieldName = ResultsHelpers.ReadOptionalField(this, da, "Field", "U");

            if (!ResultsHelpers.TryResolveProvider(caseHandle, this, out var provider))
                return;

            try
            {
                var boundsField = provider.ReadField(caseHandle, fieldName, null, null);
                var bounds = boundsField?.Bounds ?? BoundingBox.Empty;

                var gridPoints = ResultsHelpers.BuildPlaneGrid(plane, bounds, resolution, out var cols, out var rows);
                var field = provider.ReadField(caseHandle, fieldName, null, gridPoints);
                if (field == null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Section sampling returned no data.");
                    return;
                }

                var values = ResultsHelpers.ExtractValues(field);
                var mesh = ResultsHelpers.BuildGridMesh(gridPoints, cols, rows);
                ResultsHelpers.ApplyVertexColors(mesh, values);

                da.SetData(0, mesh);
                da.SetDataList(1, values);
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex, caseHandle.Engine);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("SecField");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.SectionPlaneField);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
