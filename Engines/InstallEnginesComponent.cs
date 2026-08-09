using System;
using System.IO;
using System.Text;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Engines.FluidX3D;
using AeroGH.Engines.OpenFoam;

namespace AeroGH.Engines
{
    /// <summary>
    /// Reports which CFD engines this machine can actually run and prints the setup
    /// recipe for the ones it cannot. Nothing here installs anything: the engines are
    /// large third-party toolchains, and silently downloading one behind a Grasshopper
    /// component would be a poor trade for the few minutes it saves.
    /// </summary>
    public sealed class InstallEnginesComponent : AeroComponentBase
    {
        public InstallEnginesComponent()
            : base("Install Engines", "Install",
                "Detect the CFD engines AeroGH can drive and show installation guidance.",
                AeroCategories.Utilities)
        {
        }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddBoolean("Install", "I",
                "When true, show step-by-step installation instructions (does not auto-install).",
                InputTier.Primary, defaultValue: false);
            inputs.AddText("Engine", "E",
                "Engine to check: OpenFOAM, FluidX3D, or All.",
                InputTier.Optional, defaultValue: "All");
            inputs.AddText("Save Bridge To", "B",
                "Folder to write the FluidX3D bridge setup.cpp into, ready to copy over FluidX3D/src/setup.cpp.",
                InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Status", "S", "Availability and guidance.", GH_ParamAccess.item);
            pManager.AddBooleanParameter("Available", "A",
                "True when every checked engine is runnable.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var install = false;
            GetData(da, "Install", ref install);

            var engine = "All";
            GetData(da, "Engine", ref engine);
            engine = string.IsNullOrWhiteSpace(engine) ? "All" : engine.Trim();

            var all = engine.Equals("All", StringComparison.OrdinalIgnoreCase);
            var wantsOpenFoam = all || IsOpenFoam(engine);
            var wantsFluidX3d = all || IsFluidX3d(engine);

            if (!wantsOpenFoam && !wantsFluidX3d)
            {
                da.SetData(0, $"Engine '{engine}' is not known to this build. Try OpenFOAM, FluidX3D, or All.");
                da.SetData(1, false);
                return;
            }

            var sb = new StringBuilder();
            var available = true;

            if (wantsOpenFoam)
                available &= ReportOpenFoam(sb, install);

            if (wantsFluidX3d)
            {
                if (sb.Length > 0) sb.AppendLine();
                available &= ReportFluidX3d(sb, install, da);
            }

            da.SetData(0, sb.ToString().Trim());
            da.SetData(1, available);
        }

        private static bool IsOpenFoam(string engine)
            => engine.Equals("OpenFOAM", StringComparison.OrdinalIgnoreCase);

        private static bool IsFluidX3d(string engine)
            => engine.Equals("FluidX3D", StringComparison.OrdinalIgnoreCase) ||
               engine.Equals("FluidX", StringComparison.OrdinalIgnoreCase) ||
               engine.Equals("LBM", StringComparison.OrdinalIgnoreCase);

        // ---- OpenFOAM ---------------------------------------------------------

        private static bool ReportOpenFoam(StringBuilder sb, bool install)
        {
            var available = new OpenFoamProvider().IsAvailable(out var detail);

            sb.AppendLine(available ? "OpenFOAM is available." : "OpenFOAM was not detected.");
            if (!string.IsNullOrWhiteSpace(detail))
                sb.AppendLine(detail);

            if (install)
            {
                sb.AppendLine();
                sb.AppendLine("--- OpenFOAM installation (manual) ---");
                sb.AppendLine(WslInstructions());
                sb.AppendLine();
                sb.AppendLine(BlueCfdInstructions());
            }
            else if (!available)
            {
                sb.AppendLine("Set Install=true for step-by-step WSL / blueCFD-Core instructions.");
            }

            return available;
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

        // ---- FluidX3D ---------------------------------------------------------

        private bool ReportFluidX3d(StringBuilder sb, bool install, IGH_DataAccess da)
        {
            FluidX3dRunner.InvalidateCache();
            var available = FluidX3dRunner.TryDetect(out var runtime, out var detail);

            sb.AppendLine(available ? "FluidX3D is available." : "FluidX3D was not detected.");
            if (!string.IsNullOrWhiteSpace(detail))
                sb.AppendLine(detail);

            if (available && runtime.BridgeVersion != FluidX3dRunner.ExpectedBridgeVersion)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "The FluidX3D build carries a different bridge version than this AeroGH expects.");
            }

            var target = ReadBridgeTarget(da);
            if (!string.IsNullOrWhiteSpace(target))
            {
                sb.AppendLine();
                sb.AppendLine(WriteBridge(target));
            }

            if (install)
            {
                sb.AppendLine();
                sb.AppendLine("--- FluidX3D installation (manual) ---");
                sb.AppendLine(FluidX3dInstructions());
            }
            else if (!available)
            {
                sb.AppendLine("Set Install=true for the build recipe, and connect a folder to " +
                              "'Save Bridge To' to get the setup.cpp you need to compile.");
            }

            return available;
        }

        private string ReadBridgeTarget(IGH_DataAccess da)
        {
            if (!InputHasData("Save Bridge To"))
                return null;

            string target = null;
            GetData(da, "Save Bridge To", ref target);
            return string.IsNullOrWhiteSpace(target) ? null : target.Trim();
        }

        private string WriteBridge(string targetDirectory)
        {
            try
            {
                var path = FluidX3dCaseWriter.WriteBridgeSource(targetDirectory);
                return path == null
                    ? "Could not read the embedded bridge source from this AeroGH build."
                    : $"Bridge source written to {path}\n" +
                      "Copy it over FluidX3D/src/setup.cpp and rebuild.";
            }
            catch (Exception ex)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Could not write the bridge source: " + ex.Message);
                return "Could not write the bridge source to " + targetDirectory + ".";
            }
        }

        private static string FluidX3dInstructions()
        {
            return
                "FluidX3D is a GPU lattice-Boltzmann solver. It has no plugin system, so the\n" +
                "AeroGH bridge is a setup.cpp you compile into the binary once.\n" +
                "  1. Install a GPU driver with an OpenCL runtime (NVIDIA, AMD, Intel, or Apple).\n" +
                "  2. git clone https://github.com/ProjectPhysX/FluidX3D\n" +
                "  3. Connect a folder to this component's 'Save Bridge To' input, then copy the\n" +
                "     setup.cpp it writes over FluidX3D/src/setup.cpp.\n" +
                "     (Every case folder AeroGH writes also contains it, at aerogh/setup.cpp.)\n" +
                "  4. In FluidX3D/src/defines.hpp:\n" +
                "       comment out  #define BENCHMARK              (it disables all setups)\n" +
                "       uncomment    #define EQUILIBRIUM_BOUNDARIES (open wind-tunnel faces)\n" +
                "       uncomment    #define SUBGRID                (LES, needed at building scale)\n" +
                "     Leave D3Q19 and FP16S alone, and leave INTERACTIVE_GRAPHICS off.\n" +
                "  5. Build: ./make.sh on Linux/macOS, or FluidX3D.sln (Release x64) on Windows.\n" +
                $"  6. Point AeroGH at the result: set {FluidX3dRunner.ExecutableEnvironmentVariable}\n" +
                "     to the executable, or put it on PATH.\n" +
                "  AeroGH probes each candidate for the bridge banner, so a stock FluidX3D build\n" +
                "  is reported as missing the bridge rather than launched by mistake.\n" +
                "  Full notes: Engines/FluidX3D/README.md in the AeroGH source.";
        }

        protected override System.Drawing.Bitmap Icon => null;

        public override Guid ComponentGuid => GuidRegistry.Parse(GuidRegistry.InstallEngines);

        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
