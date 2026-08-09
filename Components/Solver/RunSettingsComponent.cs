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
                   "Configure compute resources, how long to run, and when to stop.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            // Budget and stopping rule are on the capsule; the rest is disclosed with the
            // "+" in declaration order.
            inputs.AddInteger("Cores", "C", "CPU cores for decomposition (OpenFOAM track).",
                              InputTier.Primary, 4);
            inputs.AddInteger("GPU Device", "GPU", "GPU device index for LBM engines (-1 = CPU).",
                              InputTier.Optional, -1);
            inputs.AddInteger("Max Iterations", "MaxIt", "Maximum solver iterations before stopping.",
                              InputTier.Primary, 1000);
            inputs.AddNumber("Convergence Criterion", "Conv", "Residual threshold for convergence.",
                             InputTier.Primary, 1e-4);
            inputs.AddInteger("Write Interval", "Write", "Iterations between field writes.",
                              InputTier.Optional, 100);

            // An engine that only runs forwards in time reaches a steady answer by averaging
            // one, so how long to run and how much of it to throw away are the two dials
            // that decide whether the result is a mean or a snapshot.
            inputs.AddNumber("Physical Duration", "T",
                             "Seconds of physical time to simulate. Required by transient and " +
                             "time-averaged runs; a steady solver ignores it. Empty lets the engine " +
                             "pick a few flow-through times from the domain length and wind speed.",
                             InputTier.Optional);
            inputs.AddNumber("Washout Fraction", "W",
                             "Fraction of the run discarded before averaging starts, letting the " +
                             "start-up transient leave the domain. Half the run is the usual " +
                             "conservative choice; below about 0.3 the mean is still contaminated.",
                             InputTier.Optional, 0.5);
            inputs.AddNumber("Target Lattice Velocity", "uL",
                             "Reference speed in lattice units, for engines that solve in them. " +
                             "Lower is more accurate and more stable and costs proportionally more " +
                             "time steps; above about 0.1 compressibility error becomes visible. " +
                             "Empty leaves the choice to the engine.",
                             InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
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

            var duration = SolverHelpers.ReadOptionalNumber(this, da, "Physical Duration", 0.0);
            if (duration > 0)
                run.EndTime = duration;

            var washout = SolverHelpers.ReadOptionalNumber(this, da, "Washout Fraction", 0.5);
            if (washout < 0.0 || washout >= 1.0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Washout fraction must be between 0 and 1. Falling back to half the run.");
                washout = 0.5;
            }
            else if (washout < 0.3)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                    $"Averaging opens after {washout:P0} of the run. The start-up transient usually " +
                    "needs a few flow-through times to leave the domain, so the mean may still " +
                    "carry it.");
            }
            run.WashoutFraction = washout;

            var latticeVelocity = SolverHelpers.ReadOptionalNumber(this, da, "Target Lattice Velocity", 0.0);
            if (latticeVelocity > 0)
            {
                // Above roughly 0.1 the compressibility error of the method shows up in an
                // incompressible case; the planner clamps at 0.2, so say so here rather than
                // letting the value be silently ignored.
                if (latticeVelocity > 0.1)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                        $"A target lattice velocity of {latticeVelocity:0.###} puts the lattice Mach " +
                        "number above 0.17, where the method's compressibility error becomes visible. " +
                        "Values around 0.05 are the usual compromise.");
                }
                run.TargetLatticeVelocity = latticeVelocity;
            }

            da.SetData(0, new GH_RunConfig(run));
        }

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.RunSettings);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
