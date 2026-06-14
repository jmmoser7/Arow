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

        public RunConfig Duplicate() => (RunConfig)MemberwiseClone();

        public override string ToString()
            => $"RunConfig(cores {Cores}, gpu {GpuDevice}, maxIter {MaxIterations}, conv {ConvergenceCriterion:0.0e0})";
    }
}
