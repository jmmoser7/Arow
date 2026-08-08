using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Components.Utilities
{
    public class TemplateLoaderComponent : AeroComponentBase
    {
        public TemplateLoaderComponent()
            : base("Template Loader", "Template",
                   "Load a pre-wired Grasshopper study template by type.",
                   AeroCategories.Utilities) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddText("Study Type", "Type",
                           "Study template: wind, terrain, buoyancy, or streamer.",
                           InputTier.Primary, "wind");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Info", "Info", "Template description and wiring notes.",
                                      GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Study Type"))
                return;

            string studyType = null;
            if (!GetData(da, "Study Type", ref studyType) || string.IsNullOrWhiteSpace(studyType))
            {
                ReportUnusableInput("Study Type", "Study Type was empty.");
                return;
            }

            if (!TryDescribeTemplate(studyType, out var info))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, info);
                return;
            }

            da.SetData(0, info);
        }

        private static bool TryDescribeTemplate(string studyType, out string info)
        {
            switch (studyType.Trim().ToLowerInvariant())
            {
                case "wind":
                    info = "Wind study template: Wind Domain Box -> ABL Inflow -> Auto Mesh -> "
                         + "Solver Settings (steady RANS) -> Wind Simulation -> Load Results / Probe Points. "
                         + "Use Multi-Direction Run for a wind rose sweep.";
                    return true;
                case "terrain":
                    info = "Terrain study template: Terrain Domain (re-base geometry) -> Boundary Tag "
                         + "-> Auto Mesh with refinement -> Wind Simulation on complex topography. "
                         + "Check Domain Inspector clearances before meshing.";
                    return true;
                case "buoyancy":
                    info = "Buoyancy study template: interior mesh -> Thermal Boundary + Opening Vent "
                         + "-> Stack / Plume Setup -> Buoyancy Simulation -> Ventilation Metrics (ACH, age of air).";
                    return true;
                case "streamer":
                    info = "Streamer template: solved Case handle -> Streamlines / Pathline Particle Trace "
                         + "with vector glyphs and result legend for flow visualization.";
                    return true;
                default:
                    info = "Unknown study type. Use wind, terrain, buoyancy, or streamer.";
                    return false;
            }
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Template");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.TemplateLoader);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
