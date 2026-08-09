using System;
using System.Text;
using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// Checks OpenFOAM availability and prints installation guidance for WSL or blueCFD-Core.
    /// </summary>
    public sealed class InstallEnginesComponent : AeroComponentBase
    {
        public InstallEnginesComponent()
            : base("Install Engines", "Install",
                "Detect OpenFOAM (WSL or blueCFD-Core) and show installation guidance.",
                AeroCategories.Utilities)
        {
        }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddBoolean("Install", "I",
                "When true, show step-by-step installation instructions (does not auto-install).",
                InputTier.Primary, defaultValue: false);
            inputs.AddText("Engine", "E",
                "Engine to check (currently only OpenFOAM is supported).",
                InputTier.Optional, defaultValue: "OpenFOAM");
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Status", "S", "Availability and guidance.", GH_ParamAccess.item);
            pManager.AddBooleanParameter("Available", "A", "True when OpenFOAM is runnable.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var install = false;
            GetData(da, "Install", ref install);

            var engine = "OpenFOAM";
            GetData(da, "Engine", ref engine);

            if (!string.IsNullOrWhiteSpace(engine) &&
                !engine.Equals("OpenFOAM", StringComparison.OrdinalIgnoreCase) &&
                !engine.Equals("OpenFoam", StringComparison.OrdinalIgnoreCase))
            {
                da.SetData(0, $"Engine '{engine}' is not yet supported. Only OpenFOAM is available in this build.");
                da.SetData(1, false);
                return;
            }

            var available = new OpenFoamProvider().IsAvailable(out var detail);
            var sb = new StringBuilder();

            if (available)
            {
                sb.AppendLine("OpenFOAM is available.");
                sb.AppendLine(detail);
            }
            else
            {
                sb.AppendLine("OpenFOAM was not detected.");
                if (!string.IsNullOrWhiteSpace(detail))
                    sb.AppendLine(detail);
            }

            if (install)
            {
                sb.AppendLine();
                sb.AppendLine("--- Installation guidance (manual) ---");
                sb.AppendLine(WslInstructions());
                sb.AppendLine();
                sb.AppendLine(BlueCfdInstructions());
                sb.AppendLine();
                sb.AppendLine("After installing, re-run this component with Install=false to verify detection.");
            }
            else if (!available)
            {
                sb.AppendLine();
                sb.AppendLine("Set Install=true for step-by-step WSL / blueCFD-Core instructions.");
            }

            da.SetData(0, sb.ToString().Trim());
            da.SetData(1, available);
        }

        private static string WslInstructions()
        {
            return
                "WSL (recommended on Windows 10/11):\n" +
                "  1. Open PowerShell as Administrator: wsl --install\n" +
                "  2. Restart, then open Ubuntu.\n" +
                "  3. Add OpenFOAM (example for OpenFOAM Foundation packages):\n" +
                "       sudo apt update\n" +
                "       sudo apt install openfoam-default\n" +
                "  4. Verify: wsl bash -lc \"source /opt/openfoam*/etc/bashrc; which simpleFoam\"\n" +
                "  AeroGH runs OpenFOAM commands through WSL automatically.";
        }

        private static string BlueCfdInstructions()
        {
            return
                "blueCFD-Core (native Windows):\n" +
                "  1. Download blueCFD-Core from blueCAPE (OpenFOAM for Windows).\n" +
                "  2. Install to C:\\Program Files\\blueCFD-Core* (default location).\n" +
                "  3. Launch blueCFD-Core once to initialize the environment.\n" +
                "  4. Verify simpleFoam is on PATH inside the blueCFD MSYS shell.\n" +
                "  AeroGH detects blueCFD under Program Files and runs via its bash.";
        }

        protected override System.Drawing.Bitmap Icon => null;

        public override Guid ComponentGuid => GuidRegistry.Parse(GuidRegistry.InstallEngines);

        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
