using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// A sampled CFD field returned from a solved case. Holds co-located sample points
    /// with either scalar or vector values, ready for native GH coloring/legends.
    /// Vector fields populate <see cref="Vectors"/>; scalar fields populate <see cref="Scalars"/>.
    /// </summary>
    public sealed class FieldResult
    {
        /// <summary>Raw field name as stored by the engine (e.g. "U", "p", "T").</summary>
        public string FieldName { get; set; }

        public FieldKind? Kind { get; set; }

        public bool IsVector { get; set; }

        /// <summary>Sample locations (cell centers, probe points, or slice nodes).</summary>
        public List<Point3d> Points { get; } = new List<Point3d>();

        /// <summary>Scalar values, index-aligned with <see cref="Points"/> (scalar fields, or vector magnitudes).</summary>
        public List<double> Scalars { get; } = new List<double>();

        /// <summary>Vector values, index-aligned with <see cref="Points"/> (vector fields only).</summary>
        public List<Vector3d> Vectors { get; } = new List<Vector3d>();

        public double Time { get; set; }

        public BoundingBox Bounds { get; set; }

        /// <summary>The case this field was read from (for re-sampling / provenance).</summary>
        public CaseHandle Source { get; set; }

        public int Count => Points.Count;

        public override string ToString()
            => $"FieldResult({FieldName}, {(IsVector ? "vector" : "scalar")}, {Count} samples @ t={Time})";
    }
}
