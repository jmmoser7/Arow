using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Visualization
{
    public class StreamlinesComponent : AeroComponentBase
    {
        public StreamlinesComponent()
            : base("Streamlines", "Stream",
                   "Integrate streamlines through a vector field (RK4 + IDW interpolation).",
                   AeroCategories.Visualization) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Field", "F", "Vector field result.",
                            () => new Param_FieldResult(), InputTier.Primary);
            inputs.AddPoint("Seeds", "S", "Seed points for streamline integration.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Step Size", "h", "Integration step length (default: auto).", InputTier.Optional);
            inputs.AddInteger("Max Steps", "N", "Maximum integration steps per seed.", InputTier.Optional, 500);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddCurveParameter("Streamlines", "C", "Integrated streamline polylines.", GH_ParamAccess.list);
            pManager.AddColourParameter("Colours", "Col", "Colour per streamline (mean speed).", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var haveField = RequireInput("Field");
            var haveSeeds = RequireInput("Seeds");
            if (!haveField || !haveSeeds)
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

            var seeds = new List<Point3d>();
            if (!GetDataList(da, "Seeds", seeds) || seeds.Count == 0)
            {
                ReportUnusableInput("Seeds", "Seeds contained no valid start points.");
                return;
            }

            var stepSize = VisualizationHelpers.EstimateSpacing(field) * 0.5;
            if (InputHasData("Step Size"))
                GetData(da, "Step Size", ref stepSize);
            if (stepSize <= 0) stepSize = 0.1;

            var maxSteps = 500;
            if (InputHasData("Max Steps"))
                GetData(da, "Max Steps", ref maxSteps);

            var bounds = field.Bounds;
            var curves = new List<Curve>();
            var colours = new List<System.Drawing.Color>();
            var allSpeeds = new List<double>();

            foreach (var seed in seeds)
            {
                var pl = VisualizationHelpers.TraceStreamline(field, seed, stepSize, maxSteps, bounds, out var speeds);
                if (pl == null) continue;

                curves.Add(pl.ToNurbsCurve());
                var meanSpeed = 0.0;
                foreach (var s in speeds) meanSpeed += s;
                if (speeds.Count > 0) meanSpeed /= speeds.Count;
                allSpeeds.Add(meanSpeed);
            }

            VisualizationHelpers.ComputeDomain(allSpeeds, out var minSpeed, out var maxSpeed);
            foreach (var speed in allSpeeds)
                colours.Add(VisualizationHelpers.SpeedColor(speed, minSpeed, maxSpeed));

            da.SetDataList(0, curves);
            da.SetDataList(1, colours);
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Stream");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.Streamlines);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
