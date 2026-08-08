using System.Collections.Generic;
using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Components.Visualization
{
    public class ResultLegendComponent : AeroComponentBase
    {
        public ResultLegendComponent()
            : base("Result Legend", "Legend",
                   "Build CFD colour legend swatches and labels for field values.",
                   AeroCategories.Visualization) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddNumber("Values", "V", "Sample values defining the legend domain.", InputTier.Primary, access: GH_ParamAccess.list);
            inputs.AddText("Preset", "P", "Colour preset: velocity, pressure, or comfort.", InputTier.Optional, "velocity");
            inputs.AddInteger("Steps", "N", "Number of legend steps (velocity/pressure).", InputTier.Optional, 8);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddColourParameter("Colours", "C", "Legend swatch colours.", GH_ParamAccess.list);
            pManager.AddTextParameter("Legend Text", "T", "Legend labels per swatch.", GH_ParamAccess.list);
            pManager.AddNumberParameter("Domain", "D", "Value domain [min, max].", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Values"))
                return;

            var values = new List<double>();
            if (!GetDataList(da, "Values", values) || values.Count == 0)
            {
                ReportUnusableInput("Values", "Values contained no numbers to build a legend from.");
                return;
            }

            var preset = "velocity";
            if (InputHasData("Preset"))
                GetData(da, "Preset", ref preset);

            var steps = 8;
            if (InputHasData("Steps"))
                GetData(da, "Steps", ref steps);

            var legend = VisualizationHelpers.BuildLegend(preset, values, steps);

            da.SetDataList(0, legend.Colors);
            da.SetDataList(1, legend.Labels);
            da.SetDataList(2, new List<double> { legend.Min, legend.Max });
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Legend");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ResultLegend);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
