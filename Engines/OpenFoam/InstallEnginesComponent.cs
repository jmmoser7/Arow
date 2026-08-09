using System;
using System.Text;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Engines.FluidX3D;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// Checks whether a solver engine can actually run on this machine, and prints the
    /// steps to fix it when it cannot.
    ///
    /// The two engines fail in different ways. OpenFOAM is either installed or not.
    /// FluidX3D is a source tree that has to be compiled, so it needs three separate things
    /// to be true - a checkout, a compiler, an OpenCL device - and each is reported on its
    /// own line, because "not available" without saying which one is missing is not help.
    /// </summary>
    public sealed class InstallEnginesComponent : AeroComponentBase
    {
        public InstallEnginesComponent()
            : base("Install Engines", "Install",
                "Detect a solver engine (OpenFOAM or FluidX3D) and show installation guidance.",
                AeroCategories.Utilities)
        {
        }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddBoolean("Install", "I",
                "When true, show step-by-step installation instructions (does not auto-install).",
                InputTier.Primary, defaultValue: false);
            inputs.AddText("Engine", "E",
                "Engine to check: OpenFOAM or FluidX3D.",
                InputTier.Optional, defaultValue: "OpenFOAM");
            inputs.AddText("Source Path", "P",
                "For FluidX3D: the folder the repository was cloned into. Remembered between sessions.",
                InputTier.Optional, defaultValue: "");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddTextParameter("Status", "S", "Availability and guidance.", GH_ParamAccess.item);
            pManager.AddBooleanParameter("Available", "A", "True when the engine is runnable.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var install = false;
            GetData(da, "Install", ref install);

            var engineText = "OpenFOAM";
            GetData(da, "Engine", ref engineText);

            var sourcePath = string.Empty;
            GetData(da, "Source Path", ref sourcePath);

            if (IsFluidX3d(engineText))
            {
                ReportFluidX3d(da, install, sourcePath);
                return;
            }

            if (!IsOpenFoam(engineText))
            {
                da.SetData(0,
                    $"Engine '{engineText}' is not supported. This build ships OpenFOAM and FluidX3D.");
                da.SetData(1, false);
                return;
            }

            ReportOpenFoam(da, install);
        }

        private static bool IsOpenFoam(string text)
            => string.IsNullOrWhiteSpace(text) ||
               text.Trim().Replace(" ", "").Equals("openfoam", StringComparison.OrdinalIgnoreCase);

        private static bool IsFluidX3d(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var normalized = text.Trim().Replace(" ", "").Replace("-", "").Replace("_", "");
            return normalized.Equals("fluidx3d", StringComparison.OrdinalIgnoreCase) ||
                   normalized.Equals("fx3d", StringComparison.OrdinalIgnoreCase);
        }

        private void ReportOpenFoam(IGH_DataAccess da, bool install)
        {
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

        private void ReportFluidX3d(IGH_DataAccess da, bool install, string sourcePath)
        {
            var sb = new StringBuilder();

            if (!string.IsNullOrWhiteSpace(sourcePath))
            {
                if (FluidX3dToolchain.Configure(sourcePath, out var configureDetail))
                {
                    sb.AppendLine(configureDetail);
                }
                else
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, configureDetail);
                    sb.AppendLine(configureDetail);
                }
                sb.AppendLine();
            }

            var toolchain = new FluidX3dToolchain();
            var available = toolchain.IsAvailable(out _);

            sb.AppendLine(available ? "FluidX3D is ready to build and run." : "FluidX3D is not ready.");
            sb.AppendLine();
            sb.AppendLine(toolchain.Describe());

            if (install)
            {
                sb.AppendLine();
                sb.AppendLine("--- Installation guidance (manual) ---");
                sb.AppendLine(FluidX3dInstructions());
            }
            else if (!available)
            {
                sb.AppendLine();
                sb.AppendLine("Set Install=true for step-by-step FluidX3D setup instructions.");
            }

            if (available)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                    "FluidX3D is a preview-tier engine: it has no wall functions and cannot apply an " +
                    "aerodynamic roughness length, so use it to explore, not to certify.");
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
                "  4. Verify: wsl bash -lc \"source /opt/openfoam*/etc/bashrc; which foamRun || which simpleFoam\"\n" +
                "  AeroGH runs OpenFOAM commands through WSL automatically.";
        }

        private static string BlueCfdInstructions()
        {
            return
                "blueCFD-Core (native Windows):\n" +
                "  1. Download blueCFD-Core from blueCAPE (OpenFOAM for Windows).\n" +
                "  2. Install to C:\\Program Files\\blueCFD-Core* (default location).\n" +
                "  3. Launch blueCFD-Core once to initialize the environment.\n" +
                "  4. Verify: call setvars_OF*.bat then `where foamRun` (OpenFOAM 12+) or `where simpleFoam`.\n" +
                "  AeroGH detects blueCFD under Program Files and runs via setvars (2024+) or MSYS bash.";
        }

        private static string FluidX3dInstructions()
        {
            return
                "FluidX3D (GPU lattice-Boltzmann, compiled per configuration):\n" +
                "\n" +
                "  Windows, using the GPU (recommended):\n" +
                "    1. Install the GPU vendor's Windows driver. It contains the OpenCL runtime.\n" +
                "    2. Unpack a MinGW-w64 toolchain, for instance w64devkit:\n" +
                "         https://github.com/skeeto/w64devkit/releases\n" +
                "       Put it on PATH, or in %USERPROFILE%\\tools\\w64devkit, or point the\n" +
                "       FLUIDX3D_CXX environment variable at its g++.exe.\n" +
                "    3. Clone the source tree:\n" +
                "         git clone https://github.com/ProjectPhysX/FluidX3D\n" +
                "    4. Set this component's Source Path input to that folder.\n" +
                "\n" +
                "  WSL, without the GPU:\n" +
                "    The Nvidia WSL driver offers CUDA but no OpenCL device, so a build inside WSL\n" +
                "    runs on the CPU and is roughly an order of magnitude slower. Use it only when\n" +
                "    no Windows compiler is available:\n" +
                "      wsl --install\n" +
                "      sudo apt install g++ make git ocl-icd-opencl-dev clinfo pocl-opencl-icd\n" +
                "      clinfo --list   (confirms a device exists)\n" +
                "\n" +
                "  AeroGH generates src/setup.cpp and src/defines.hpp for each case and compiles them\n" +
                "  against the checkout. The first build of a given configuration takes a few minutes;\n" +
                "  after that the binary is cached beside the case and reused.";
        }


        public override Guid ComponentGuid => GuidRegistry.Parse(GuidRegistry.InstallEngines);

        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
