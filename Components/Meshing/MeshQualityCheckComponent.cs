using System.Collections.Generic;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Meshing
{
    public class MeshQualityCheckComponent : AeroComponentBase
    {
        public MeshQualityCheckComponent()
            : base("Mesh Quality Check", "MeshQC",
                   "Inspect a mesh handle for validity and checkMesh-style metrics.",
                   AeroCategories.Meshing) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Mesh", "M", "Mesh handle to inspect.",
                            () => new Param_MeshHandle(), InputTier.Primary);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddBooleanParameter("Passed", "P", "True when the mesh handle reports valid.", GH_ParamAccess.item);
            pManager.AddTextParameter("Metrics", "M", "Mesh quality report lines.", GH_ParamAccess.list);
            pManager.AddIntegerParameter("Problem Cells", "C", "Estimated problem cell count from the report.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Mesh"))
                return;

            GH_MeshHandle meshGoo = null;
            if (!GetData(da, "Mesh", ref meshGoo) || meshGoo?.Value == null)
            {
                ReportUnusableInput("Mesh", "Mesh could not be read. Connect the Mesh output of Auto Mesh.");
                return;
            }

            var mesh = meshGoo.Value;
            var metrics = new List<string>(mesh.Report);

            if (metrics.Count == 0)
            {
                metrics.Add(mesh.IsValid
                    ? $"Mesh handle is valid ({mesh.CellCount:N0} cells, {mesh.Engine})."
                    : $"Mesh handle is INVALID ({mesh.CellCount:N0} cells, {mesh.Engine}).");
                if (!string.IsNullOrEmpty(mesh.CaseDirectory))
                    metrics.Add($"Case directory: {mesh.CaseDirectory}");
            }

            var passed = mesh.IsValid;
            var problemCells = MeshingHelpers.ParseProblemCellCount(mesh);

            da.SetData(0, passed);
            da.SetDataList(1, metrics);
            da.SetData(2, problemCells);

            if (!passed)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Mesh failed quality checks.");
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("MeshQC");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.MeshQualityCheck);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
