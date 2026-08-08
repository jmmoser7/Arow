using System.Collections.Generic;
using System.IO;
using System.Linq;
using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Components.Utilities
{
    public class CaseManagerComponent : AeroComponentBase
    {
        public CaseManagerComponent()
            : base("Case Manager", "Cases",
                   "List and manage CFD case folders in a project directory.",
                   AeroCategories.Utilities) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddText("Project Directory", "Dir", "Root project folder containing case sub-folders.",
                           InputTier.Primary);
            inputs.AddBoolean("Clean", "Clean", "Report stale artifacts that would be cleaned.",
                              InputTier.Optional, false);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Case List", "Cases", "Case sub-folder names.", GH_ParamAccess.list);
            pManager.AddTextParameter("Status", "S", "Listing or clean preview summary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Project Directory"))
                return;

            string projectDir = null;
            if (!GetData(da, "Project Directory", ref projectDir) || string.IsNullOrWhiteSpace(projectDir))
            {
                ReportUnusableInput("Project Directory", "Project Directory was empty.");
                return;
            }

            if (!Directory.Exists(projectDir))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"Directory not found: {projectDir}");
                return;
            }

            var clean = false;
            GetData(da, "Clean", ref clean);

            var cases = Directory.GetDirectories(projectDir)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .OrderBy(name => name)
                .ToList();

            string status;
            if (clean)
            {
                var cleanNotes = new List<string>();
                foreach (var caseName in cases)
                {
                    var caseDir = Path.Combine(projectDir, caseName);
                    var staleTimes = Directory.GetDirectories(caseDir, "[0-9]*")
                        .Select(Path.GetFileName)
                        .Where(name => !string.IsNullOrEmpty(name))
                        .ToList();
                    var processorDirs = Directory.GetDirectories(caseDir, "processor*")
                        .Select(Path.GetFileName)
                        .Where(name => !string.IsNullOrEmpty(name))
                        .ToList();

                    if (staleTimes.Count > 0 || processorDirs.Count > 0)
                    {
                        cleanNotes.Add($"{caseName}: would remove {staleTimes.Count} time folder(s)"
                                     + $" and {processorDirs.Count} processor folder(s) (not executed).");
                    }
                }

                status = cleanNotes.Count > 0
                    ? string.Join(" ", cleanNotes)
                    : $"No stale time or processor folders found in {cases.Count} case folder(s).";
            }
            else
            {
                status = cases.Count == 0
                    ? $"No case sub-folders found in '{projectDir}'."
                    : $"Found {cases.Count} case folder(s) in '{projectDir}'.";
            }

            da.SetDataList(0, cases);
            da.SetData(1, status);
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Cases");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.CaseManager);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
