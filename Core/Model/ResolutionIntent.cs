using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// How finely to resolve the flow, stated in terms every engine can answer rather than
    /// in one engine's meshing vocabulary. The dial is "cells across the narrowest building",
    /// which is how the wind-engineering guidance is written (COST 732 asks for at least 10).
    ///
    /// Two cell sizes fall out of this and both matter. The background cell is what a
    /// refining engine starts from; the surface cell is what actually lands on the geometry.
    /// A uniform-lattice engine has no refinement, so it must run the whole domain at the
    /// surface cell size - which is exactly why its cost estimate needs to be shown before
    /// the run rather than discovered during it.
    ///
    /// Engine-specific knobs (snappyHexMesh feature angles, prism layers, grading ratios)
    /// live in <see cref="Advanced"/> under their own schema, not here.
    /// </summary>
    public sealed class ResolutionIntent
    {
        public AeroDomain Domain { get; set; }

        /// <summary>Background cell size in model units. If 0, derived from the quality preset.</summary>
        public double BaseCellSize { get; set; }

        /// <summary>Named quality preset: "draft", "balanced", or "fine".</summary>
        public string QualityPreset { get; set; } = "balanced";

        /// <summary>
        /// Target number of cells across the narrowest building, at the finest level.
        /// Null derives the cell size from the quality preset instead.
        /// </summary>
        public int? CellsAcrossBuilding { get; set; }

        /// <summary>
        /// How many times the background cell is halved to reach the surface cell.
        /// Null uses the quality preset. An engine without local refinement reports 0 and
        /// resolves the whole domain at <see cref="ResolveSurfaceCellSize"/>.
        /// </summary>
        public int? RefinementDepth { get; set; }

        /// <summary>Local refinement zones. Advisory: a uniform-grid engine ignores them.</summary>
        public List<RefinementRegion> Refinements { get; } = new List<RefinementRegion>();

        /// <summary>Engine-specific meshing overrides, keyed by schema (e.g. "openfoam.snappy").</summary>
        public AeroSettings Advanced { get; set; }

        /// <summary>
        /// The background cell size this intent resolves to, in model units. Every engine
        /// starts from a Cartesian background grid, so this is where cost is decided and it
        /// belongs with the intent rather than inside one engine's writer.
        /// </summary>
        public double ResolveBaseCellSize()
        {
            if (BaseCellSize > 0)
                return BaseCellSize;

            // Sizing from "cells across the building" makes the accuracy/cost trade explicit:
            // the cell that lands on the geometry is the narrowest building side over that
            // count, and the background cell is that size scaled back up by the refinement.
            if (CellsAcrossBuilding.HasValue && CellsAcrossBuilding.Value > 0)
            {
                var span = NarrowestBuildingSpan();
                if (span > 0)
                {
                    var surfaceCell = span / CellsAcrossBuilding.Value;
                    return System.Math.Max(surfaceCell * System.Math.Pow(2, ResolveRefinementDepth()), 1e-3);
                }
            }

            var diag = DomainDiagonal();
            switch ((QualityPreset ?? "balanced").ToLowerInvariant())
            {
                case "draft": return System.Math.Max(diag / 40.0, 0.5);
                case "fine": return System.Math.Max(diag / 120.0, 0.1);
                default: return System.Math.Max(diag / 80.0, 0.25);
            }
        }

        /// <summary>Refinement depth: the explicit override, else the preset's.</summary>
        public int ResolveRefinementDepth()
        {
            if (RefinementDepth.HasValue && RefinementDepth.Value >= 0)
                return RefinementDepth.Value;

            switch ((QualityPreset ?? "balanced").ToLowerInvariant())
            {
                case "draft": return 2;
                case "fine": return 5;
                default: return 3;
            }
        }

        /// <summary>
        /// The cell size that actually lands on the geometry. This is the number the
        /// accuracy guidance is written against, and the one a uniform-grid engine has to
        /// adopt everywhere.
        /// </summary>
        public double ResolveSurfaceCellSize()
            => ResolveBaseCellSize() / System.Math.Pow(2, ResolveRefinementDepth());

        /// <summary>Cells in the background grid, before any local refinement.</summary>
        public long EstimateBackgroundCells() => EstimateCellsAt(ResolveBaseCellSize());

        /// <summary>
        /// Cells if the whole domain were resolved at the surface cell size. This is the
        /// honest cost of a uniform lattice, and it is typically thousands of times the
        /// background count, so it is worth reporting before a run rather than after.
        /// </summary>
        public long EstimateUniformCells() => EstimateCellsAt(ResolveSurfaceCellSize());

        private long EstimateCellsAt(double cell)
        {
            if (Domain == null || cell <= 0)
                return 0;

            if (!TryDomainExtents(out var dx, out var dy, out var dz))
                return 0;

            return (long)System.Math.Ceiling(dx / cell)
                 * (long)System.Math.Ceiling(dy / cell)
                 * (long)System.Math.Ceiling(dz / cell);
        }

        /// <summary>Domain extents along the flow frame (X streamwise, Y lateral, Z up).</summary>
        public bool TryDomainExtents(out double dx, out double dy, out double dz)
        {
            dx = dy = dz = 0;
            if (Domain == null) return false;

            if (Domain.IsOriented)
            {
                dx = Domain.LocalExtents[0].Length;
                dy = Domain.LocalExtents[1].Length;
                dz = Domain.LocalExtents[2].Length;
                return true;
            }

            var b = Domain.Bounds;
            if (!b.IsValid) return false;
            dx = b.Max.X - b.Min.X;
            dy = b.Max.Y - b.Min.Y;
            dz = b.Max.Z - b.Min.Z;
            return true;
        }

        /// <summary>
        /// Diagonal of the tunnel itself. Using the world bounding box would coarsen the mesh
        /// for no reason as soon as the wind direction rotated the box.
        /// </summary>
        private double DomainDiagonal()
        {
            if (TryDomainExtents(out var dx, out var dy, out var dz))
                return new Vector3d(dx, dy, dz).Length;
            return 100.0;
        }

        /// <summary>The characteristic length the accuracy dial is measured against.</summary>
        public double NarrowestBuildingSpan()
        {
            var b = Domain?.GeometryBounds ?? BoundingBox.Unset;
            if (!b.IsValid) return 0.0;

            var dx = b.Max.X - b.Min.X;
            var dy = b.Max.Y - b.Min.Y;
            var dz = b.Max.Z - b.Min.Z;
            var spans = new[] { dx, dy, dz };
            var narrowest = double.MaxValue;
            foreach (var s in spans)
                if (s > 1e-9 && s < narrowest) narrowest = s;

            return narrowest == double.MaxValue ? 0.0 : narrowest;
        }

        public ResolutionIntent Duplicate()
        {
            var copy = new ResolutionIntent
            {
                Domain = Domain,
                BaseCellSize = BaseCellSize,
                QualityPreset = QualityPreset,
                CellsAcrossBuilding = CellsAcrossBuilding,
                RefinementDepth = RefinementDepth,
                Advanced = Advanced?.Duplicate(),
            };
            copy.Refinements.AddRange(Refinements);
            return copy;
        }

        public override string ToString()
            => $"ResolutionIntent({QualityPreset}, base {ResolveBaseCellSize():0.###}, surface {ResolveSurfaceCellSize():0.###})";
    }
}
