using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class RunSettingsComponent : AeroComponentBase
    {
        public RunSettingsComponent()
            : base("Run Settings", "RunSet",
                   "Configure compute resources and convergence control.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddInteger("Cores", "C", "CPU cores for decomposition (OpenFOAM track).",
                              InputTier.Primary, 4);
            inputs.AddInteger("GPU Device", "GPU", "GPU device index for LBM engines (-1 = CPU).",
                              InputTier.Optional, -1);
            inputs.AddInteger("Max Iterations", "MaxIt", "Maximum solver iterations before stopping.",
                              InputTier.Optional, 1000);
            inputs.AddNumber("Convergence Criterion", "Conv", "Residual threshold for convergence.",
                             InputTier.Optional, 1e-4);
            inputs.AddInteger("Write Interval", "Write", "Iterations between field writes.",
                              InputTier.Optional, 100);
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_RunConfig(), "Run", "Run",
                                  "Run configuration for simulation components.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var run = new RunConfig
            {
                Cores = SolverHelpers.ReadOptionalInteger(this, da, "Cores", 4),
                GpuDevice = SolverHelpers.ReadOptionalInteger(this, da, "GPU Device", -1),
                MaxIterations = SolverHelpers.ReadOptionalInteger(this, da, "Max Iterations", 1000),
                ConvergenceCriterion = SolverHelpers.ReadOptionalNumber(this, da, "Convergence Criterion", 1e-4),
                WriteInterval = SolverHelpers.ReadOptionalInteger(this, da, "Write Interval", 100),
            };

            da.SetData(0, new GH_RunConfig(run));
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.RunSettings);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
