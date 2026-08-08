using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Visualization
{
    public class VectorGlyphsComponent : AeroComponentBase
    {
        public VectorGlyphsComponent()
            : base("Vector Glyphs", "Glyphs",
                   "Draw scaled vector arrows at field sample points, coloured by magnitude.",
                   AeroCategories.Visualization) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Field", "F", "Vector field result.",
                            () => new Param_FieldResult(), InputTier.Primary);
            inputs.AddNumber("Scale", "S", "Glyph length scale factor.", InputTier.Optional, 1.0);
            inputs.AddPlane("Plane", "Pln", "Optional orientation plane (glyphs drawn in world XY if omitted).",
                            InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddLineParameter("Glyphs", "L", "Vector glyph line segments.", GH_ParamAccess.list);
            pManager.AddColourParameter("Colours", "C", "Colour per glyph by magnitude.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Field"))
                return;

            GH_FieldResult fieldGoo = null;
            if (!GetData(da, "Field", ref fieldGoo) || fieldGoo?.Value == null)
            {
                ReportUnusableInput("Field", "Field could not be read. Connect a results component output.");
                return;
            }

            var field = fieldGoo.Value;
            if (!field.IsVector || field.Count == 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Field must be a non-empty vector field.");
                return;
            }

            var scale = 1.0;
            if (InputHasData("Scale"))
                GetData(da, "Scale", ref scale);

            var usePlane = InputHasData("Plane");
            var plane = Plane.WorldXY;
            if (usePlane)
                GetData(da, "Plane", ref plane);

            var magnitudes = new List<double>();
            for (var i = 0; i < field.Vectors.Count; i++)
                magnitudes.Add(field.Vectors[i].Length);

            VisualizationHelpers.ComputeDomain(magnitudes, out var minMag, out var maxMag);

            var lines = new List<Line>();
            var colours = new List<System.Drawing.Color>();

            for (var i = 0; i < field.Count; i++)
            {
                var origin = field.Points[i];
                var vec = field.Vectors[i];
                if (usePlane)
                {
                    var n = plane.ZAxis;
                    vec = vec - n * (vec * n);
                }

                var tip = origin + vec * scale;
                lines.Add(new Line(origin, tip));
                colours.Add(VisualizationHelpers.SpeedColor(magnitudes[i], minMag, maxMag));
            }

            da.SetDataList(0, lines);
            da.SetDataList(1, colours);
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Glyphs");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.VectorGlyphs);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
