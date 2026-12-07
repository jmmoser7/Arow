using System.Collections.Generic;
using System.Threading.Tasks;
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
                   "Integrate streamlines through a vector field (parallel RK4 + spatially indexed IDW).",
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
            GH_FieldResult fieldGoo = null;
            if (!GetData(da, "Field", ref fieldGoo) || fieldGoo?.Value == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Field input is required.");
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
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "At least one seed point is required.");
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

            // Build one read-only spatial index, then integrate every seed in parallel.
            // Seed integrations are independent; results land in index-aligned arrays so
            // output order matches the Seeds list (same pattern as classic GH Parallel.For work).
            var sampler = VisualizationHelpers.FieldSampler.Build(field);
            var curves = new Curve[seeds.Count];
            var meanSpeeds = new double[seeds.Count];
            var alive = new bool[seeds.Count];
            var cancelled = false;

            Parallel.For(0, seeds.Count, (i, state) =>
            {
                if (GH_Document.IsEscapeKeyDown())
                {
                    cancelled = true;
                    state.Stop();
                    return;
                }

                var pl = sampler.TraceStreamline(seeds[i], stepSize, maxSteps, bounds, out var speeds);
                if (pl == null) return;

                var meanSpeed = 0.0;
                for (var s = 0; s < speeds.Count; s++)
                    meanSpeed += speeds[s];
                if (speeds.Count > 0) meanSpeed /= speeds.Count;

                curves[i] = pl.ToNurbsCurve();
                meanSpeeds[i] = meanSpeed;
                alive[i] = true;
            });

            if (cancelled)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Streamline integration cancelled.");

            var outCurves = new List<Curve>(seeds.Count);
            var allSpeeds = new List<double>(seeds.Count);
            for (var i = 0; i < seeds.Count; i++)
            {
                if (!alive[i]) continue;
                outCurves.Add(curves[i]);
                allSpeeds.Add(meanSpeeds[i]);
            }

            VisualizationHelpers.ComputeDomain(allSpeeds, out var minSpeed, out var maxSpeed);
            var colours = new List<System.Drawing.Color>(allSpeeds.Count);
            foreach (var speed in allSpeeds)
                colours.Add(VisualizationHelpers.SpeedColor(speed, minSpeed, maxSpeed));

            da.SetDataList(0, outCurves);
            da.SetDataList(1, colours);
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.Streamlines);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
