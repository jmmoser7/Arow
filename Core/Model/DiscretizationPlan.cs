using System;
using System.Collections.Generic;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// What an engine has decided to do with the domain, before it does it.
    ///
    /// The point of naming this is that the two engine families commit to their cost at
    /// completely different moments. OpenFOAM discovers its cell count while snappyHexMesh
    /// runs; a lattice code knows it from three multiplications. Producing the plan first,
    /// in a shape both can fill in, means the cost and the stability of a run can be shown
    /// on the canvas before anyone waits for it.
    /// </summary>
    public sealed class DiscretizationPlan
    {
        public DiscretizationStrategy Strategy { get; set; }

        /// <summary>Cells the run is expected to have. Exact for a lattice, an estimate for a mesh.</summary>
        public long CellCount { get; set; }

        /// <summary>Lattice dimensions for the grid strategies, in domain-frame X/Y/Z. Null otherwise.</summary>
        public int[] LatticeDimensions { get; set; }

        /// <summary>Background cell size in model units.</summary>
        public double BackgroundCellSize { get; set; }

        /// <summary>Cell size at the geometry surface, in model units.</summary>
        public double SurfaceCellSize { get; set; }

        /// <summary>Working-set estimate in bytes, for engines that must fit in device memory.</summary>
        public double EstimatedMemoryBytes { get; set; }

        /// <summary>The unit system the run will use.</summary>
        public Scaling Scaling { get; set; }

        /// <summary>Solver steps the run is expected to take, when that is known up front.</summary>
        public long? StepCount { get; set; }

        /// <summary>Physical seconds the run covers, for time-accurate solves.</summary>
        public double? PhysicalDuration { get; set; }

        /// <summary>Cost and fidelity advisories, including any raised by the scaling.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Everything worth saying about the plan in one line, for a component message.</summary>
        public string Summary()
        {
            var cells = CellCount > 0 ? $"{CellCount:N0} cells" : "cell count unknown";

            if (LatticeDimensions != null && LatticeDimensions.Length == 3)
            {
                cells = $"{LatticeDimensions[0]}x{LatticeDimensions[1]}x{LatticeDimensions[2]} " +
                        $"= {CellCount:N0} cells";
            }

            var parts = new List<string> { cells, $"dx {SurfaceCellSize:0.###} m" };

            if (EstimatedMemoryBytes > 0)
                parts.Add($"{EstimatedMemoryBytes / (1024.0 * 1024.0 * 1024.0):0.##} GB");

            if (StepCount.HasValue && StepCount.Value > 0)
                parts.Add($"{StepCount.Value:N0} steps");

            if (PhysicalDuration.HasValue && PhysicalDuration.Value > 0)
                parts.Add($"{PhysicalDuration.Value:0.#} s");

            return string.Join(", ", parts);
        }

        /// <summary>
        /// Pull the scaling's advisories up into the plan so a caller has one list to
        /// surface rather than two places to remember to look.
        /// </summary>
        public DiscretizationPlan CollectScalingWarnings()
        {
            if (Scaling?.Warnings != null)
                Warnings.AddRange(Scaling.Warnings);
            return this;
        }

        /// <summary>Cells in a box of the given extents at a given cell size.</summary>
        public static int[] LatticeDimensionsFor(double lengthX, double lengthY, double lengthZ, double cellSize)
        {
            if (cellSize <= 0) return null;
            return new[]
            {
                Math.Max(1, (int)Math.Ceiling(lengthX / cellSize)),
                Math.Max(1, (int)Math.Ceiling(lengthY / cellSize)),
                Math.Max(1, (int)Math.Ceiling(lengthZ / cellSize)),
            };
        }

        public override string ToString() => $"DiscretizationPlan({Strategy}, {Summary()})";
    }
}
