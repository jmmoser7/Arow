using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>A local mesh-refinement instruction (zone + level).</summary>
    public sealed class RefinementRegion
    {
        public GeometryBase Zone { get; set; }
        public int Level { get; set; } = 1;
        public string Label { get; set; }
    }

    /// <summary>
    /// The recipe for meshing (consumed by <see cref="ISolverProvider.Mesh"/>).
    /// Engine-agnostic: OpenFOAM maps it to blockMesh + snappyHexMesh; LBM maps it
    /// to a Cartesian/octree grid with immersed boundaries.
    /// </summary>
    public sealed class MeshSpec
    {
        public AeroDomain Domain { get; set; }

        /// <summary>Geometry to mesh around (buildings/terrain) as Breps or Meshes.</summary>
        public List<GeometryBase> Geometry { get; } = new List<GeometryBase>();

        /// <summary>Background/base cell size in model units. If 0, derived from the quality preset.</summary>
        public double BaseCellSize { get; set; }

        /// <summary>Named quality preset: "draft", "balanced", or "fine".</summary>
        public string QualityPreset { get; set; } = "balanced";

        public List<RefinementRegion> Refinements { get; } = new List<RefinementRegion>();

        /// <summary>Boundary-layer expansion ratios for near-wall grading (RANS track).</summary>
        public double[] GradingRatios { get; set; }

        /// <summary>Advanced overrides (e.g. snappyHexMesh feature angles, layer counts).</summary>
        public AeroSettings Advanced { get; set; }
    }

    /// <summary>
    /// A reference to a generated mesh living on disk inside a case directory.
    /// Meshes are not round-tripped through GH as geometry; this is an opaque handle
    /// plus a human-readable report.
    /// </summary>
    public sealed class MeshHandle
    {
        /// <summary>Case directory containing constant/polyMesh (OpenFOAM) or grid files (LBM).</summary>
        public string CaseDirectory { get; set; }

        public SolverEngine Engine { get; set; }

        public long CellCount { get; set; }

        public bool IsValid { get; set; }

        /// <summary>Optional preview mesh of the domain surface for viewport feedback.</summary>
        public Mesh Preview { get; set; }

        /// <summary>checkMesh-style metrics and advisories.</summary>
        public List<string> Report { get; } = new List<string>();

        public override string ToString()
            => $"MeshHandle({Engine}, {CellCount:N0} cells, {(IsValid ? "valid" : "INVALID")})";
    }
}
