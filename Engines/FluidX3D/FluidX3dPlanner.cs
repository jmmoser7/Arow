using System;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// The FluidX3D knobs that do not belong in the neutral contract, read from whichever
    /// settings bag the user attached.
    /// </summary>
    internal sealed class FluidX3dOptions
    {
        /// <summary>Device memory the lattice may occupy, in bytes.</summary>
        public double MemoryBudgetBytes { get; set; } = 4.0 * 1024 * 1024 * 1024;

        public double TargetLatticeVelocity { get; set; } = 0.05;

        public int DeviceIndex { get; set; } = -1;

        public static FluidX3dOptions From(CaseIntent intent)
        {
            var options = new FluidX3dOptions();

            // Resolution and solver settings arrive in separate bags, but nothing stops a
            // user putting everything in one, so both are consulted for every key.
            Apply(options, intent?.Resolution?.Advanced);
            Apply(options, intent?.Advanced);

            return options;
        }

        private static void Apply(FluidX3dOptions options, AeroSettings settings)
        {
            if (settings == null) return;

            if (settings.TryGet<double>(SettingsSchema.MemoryBudgetGb, out var gb) && gb > 0)
                options.MemoryBudgetBytes = gb * 1024 * 1024 * 1024;

            if (settings.TryGet<double>(SettingsSchema.TargetLatticeVelocity, out var u) && u > 0)
                options.TargetLatticeVelocity = Math.Min(u, 0.2);

            if (settings.TryGet<int>(SettingsSchema.DeviceIndex, out var device) && device >= 0)
                options.DeviceIndex = device;
        }
    }

    /// <summary>
    /// What FluidX3D will do with the domain: fill it with one cell size and voxelize the
    /// geometry into it.
    ///
    /// There is no refinement to hide behind, so the accuracy the user asked for and the
    /// cost of delivering it collide here rather than somewhere inside a mesher. Resolving
    /// an urban domain at the surface cell size a refining engine would use typically runs
    /// to hundreds of billions of cells, so the cell size is coarsened until the lattice
    /// fits the memory budget and the gap is reported as part of why the answer is a preview.
    /// </summary>
    internal sealed class FluidX3dPlanner : IDiscretizationPlanner
    {
        public DiscretizationPlan Plan(CaseIntent intent)
        {
            var options = FluidX3dOptions.From(intent);
            var resolution = intent?.Resolution ?? new ResolutionIntent { Domain = intent?.Domain };

            var requested = resolution.ResolveSurfaceCellSize();
            var cellSize = FitToBudget(intent, requested, options, out var coarsened);

            var lattice = FluidX3dLattice.Create(intent?.Domain, FlowDirection(intent), cellSize);

            var scaling = new LatticeScaling { TargetLatticeVelocity = options.TargetLatticeVelocity }
                .Resolve(intent, cellSize);

            var plan = new DiscretizationPlan
            {
                Strategy = DiscretizationStrategy.UniformLattice,
                BackgroundCellSize = cellSize,
                SurfaceCellSize = cellSize,
                LatticeDimensions = new[] { lattice.Nx, lattice.Ny, lattice.Nz },
                CellCount = lattice.CellCount,
                EstimatedMemoryBytes = lattice.EstimatedMemoryBytes,
                Scaling = scaling,
            };

            AddDurationAndSteps(intent, lattice, plan);

            if (coarsened)
            {
                plan.Warnings.Add(
                    $"The requested resolution of {requested:0.###} m everywhere would need " +
                    $"{Gigabytes(MemoryAt(intent, requested)):0.#} GB of device memory. The lattice was coarsened " +
                    $"to {cellSize:0.###} m to fit the {Gigabytes(options.MemoryBudgetBytes):0.#} GB budget. " +
                    "Features smaller than a few cells across are not resolved at that size.");
            }

            AddResolutionWarnings(resolution, cellSize, plan);

            return plan.CollectScalingWarnings();
        }

        /// <summary>
        /// The finest cell size whose lattice fits the budget. Cost scales with the cube of
        /// the cell size, so one cube-root correction lands close; rounding each axis up to
        /// a whole cell can push a just-fitting lattice back over the line, so a few percent
        /// of resolution is given up until it is inside.
        /// </summary>
        private static double FitToBudget(
            CaseIntent intent, double requested, FluidX3dOptions options, out bool coarsened)
        {
            coarsened = false;
            if (requested <= 0) return 1.0;

            var needed = MemoryAt(intent, requested);
            if (needed <= 0 || needed <= options.MemoryBudgetBytes)
                return requested;

            coarsened = true;
            var scaled = requested * Math.Pow(needed / options.MemoryBudgetBytes, 1.0 / 3.0);

            for (var attempt = 0; attempt < 8; attempt++)
            {
                if (MemoryAt(intent, scaled) <= options.MemoryBudgetBytes)
                    break;
                scaled *= 1.05;
            }

            return scaled;
        }

        private static double MemoryAt(CaseIntent intent, double cellSize)
        {
            if (cellSize <= 0) return 0;
            return FluidX3dLattice.Create(intent?.Domain, FlowDirection(intent), cellSize).EstimatedMemoryBytes;
        }

        /// <summary>
        /// A lattice-Boltzmann run is a length of physical time, not a count of iterations,
        /// and the time step is fixed by the cell size and the unit scaling. The step count
        /// is therefore a consequence of the resolution rather than something the user sets,
        /// which is worth showing before the run rather than during it.
        /// </summary>
        private static void AddDurationAndSteps(
            CaseIntent intent, FluidX3dLattice lattice, DiscretizationPlan plan)
        {
            var study = intent?.Study ?? new StudyIntent();
            var duration = study.ResolveDuration(lattice.LengthX, intent?.ReferenceSpeed() ?? 0.0);

            plan.PhysicalDuration = duration;
            plan.StepCount = plan.Scaling?.StepsFor(duration) ?? 0;

            if (plan.StepCount > 2_000_000)
            {
                plan.Warnings.Add(
                    $"The run is {plan.StepCount:N0} time steps. Shorten the physical duration or accept a " +
                    "coarser cell: halving the cell both multiplies the cells by eight and doubles the steps, " +
                    "so resolution costs time twice over on a lattice engine.");
            }
        }

        private static void AddResolutionWarnings(
            ResolutionIntent resolution, double cellSize, DiscretizationPlan plan)
        {
            var span = resolution.NarrowestBuildingSpan();
            if (span <= 0 || cellSize <= 0) return;

            var across = span / cellSize;
            if (across < 10)
            {
                plan.Warnings.Add(
                    $"The narrowest building is {across:0.#} cells across. Wind-engineering guidance asks for at " +
                    "least ten, so the flow around it is qualitative at this resolution.");
            }
        }

        private static Vector3d FlowDirection(CaseIntent intent)
            => BoundaryResolver.FlowDirection(intent?.PrimaryInflow(), intent?.Domain);

        private static double Gigabytes(double bytes) => bytes / (1024.0 * 1024.0 * 1024.0);
    }
}
