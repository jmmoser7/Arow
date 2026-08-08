namespace AeroGH.Core.Model
{
    /// <summary>
    /// Compute and convergence control: how hard and how long to run, and when to
    /// declare convergence. Kept separate from <see cref="SolverConfig"/> so the same
    /// physics setup can be run at different fidelities.
    /// </summary>
    public sealed class RunConfig
    {
        /// <summary>CPU cores for the OpenFOAM track (decomposePar). Ignored by GPU engines.</summary>
        public int Cores { get; set; } = 4;

        /// <summary>GPU device index for LBM engines. Negative = CPU/not applicable.</summary>
        public int GpuDevice { get; set; } = -1;

        /// <summary>Maximum solver iterations (steady) before stopping.</summary>
        public int MaxIterations { get; set; } = 1000;

        /// <summary>Residual threshold below which the run is considered converged.</summary>
        public double ConvergenceCriterion { get; set; } = 1e-4;

        /// <summary>How often (in iterations/time-steps) to write fields to disk.</summary>
        public int WriteInterval { get; set; } = 100;

        // ---- Transient only ----
        public double? EndTime { get; set; }
        public double? DeltaT { get; set; }
        /// <summary>Adaptive time-stepping target Courant number.</summary>
        public double? MaxCourant { get; set; }

        /// <summary>
        /// Fraction of a transient run discarded before averaging starts, letting the
        /// start-up transient convect out. Only meaningful on an engine that reaches a
        /// steady answer by averaging rather than by converging to it.
        /// </summary>
        public double WashoutFraction { get; set; } = 0.5;

        /// <summary>
        /// Reference speed expressed in lattice units, for engines that solve in them.
        /// Lower is more accurate and more stable and costs proportionally more time steps.
        /// Zero leaves the choice to the engine.
        /// </summary>
        public double TargetLatticeVelocity { get; set; }

        /// <summary>
        /// Restate the lattice-velocity target as a settings entry, which is where the
        /// engines look for it. Returns the bag unchanged when the user left it alone, so
        /// nothing is written into a case that did not ask for it.
        /// </summary>
        public AeroSettings ApplyEngineOverrides(AeroSettings settings)
        {
            if (TargetLatticeVelocity <= 0)
                return settings;

            var bag = settings?.Duplicate() ?? new AeroSettings(SettingsSchema.FluidX3d);
            bag.Set(SettingsSchema.TargetLatticeVelocity, TargetLatticeVelocity);
            return bag;
        }

        public RunConfig Duplicate() => (RunConfig)MemberwiseClone();

        public override string ToString()
            => $"RunConfig(cores {Cores}, gpu {GpuDevice}, maxIter {MaxIterations}, conv {ConvergenceCriterion:0.0e0})";
    }
}
