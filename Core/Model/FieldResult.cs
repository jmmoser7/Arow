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

        /// <summary>The physical quantity these values are, independent of the engine's naming.</summary>
        public CanonicalField? Canonical { get; set; }

        public bool IsVector { get; set; }

        /// <summary>
        /// Whether this is one moment or a mean. A steady RANS answer and a time-averaged
        /// transient answer are both "the steady field" but they are not the same number,
        /// and anything comparing two engines has to know which it is holding.
        /// </summary>
        public FieldAveraging Averaging { get; set; } = FieldAveraging.Instantaneous;

        /// <summary>Start of the averaging window in physical seconds, when averaged.</summary>
        public double? AveragingStart { get; set; }

        /// <summary>End of the averaging window in physical seconds, when averaged.</summary>
        public double? AveragingEnd { get; set; }

        /// <summary>How much trust the producing engine claims for these values.</summary>
        public FidelityTier Fidelity { get; set; } = FidelityTier.Engineering;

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

        /// <summary>
        /// Caveats about how these values were obtained (for example points that fell
        /// outside the mesh). Components surface these so a plausible-looking number is
        /// never handed over without its qualification.
        /// </summary>
        public List<string> Warnings { get; } = new List<string>();

        public int Count => Points.Count;

        /// <summary>
        /// How these values were obtained, in the terms a reader needs to judge them:
        /// a mean over a window is labelled as one, and a preview-tier result says so.
        /// </summary>
        public string Provenance()
        {
            var quantity = Canonical.HasValue ? CanonicalFields.Label(Canonical.Value) : FieldName;

            var when = Averaging == FieldAveraging.TimeMean && AveragingStart.HasValue && AveragingEnd.HasValue
                ? $"mean over {AveragingStart.Value:0.#}-{AveragingEnd.Value:0.#} s"
                : Averaging == FieldAveraging.TimeMean
                    ? "time mean"
                    : $"t = {Time:0.###}";

            return Fidelity == FidelityTier.Preview
                ? $"{quantity}, {when}, preview fidelity"
                : $"{quantity}, {when}";
        }

        public override string ToString()
            => $"FieldResult({FieldName}, {(IsVector ? "vector" : "scalar")}, {Count} samples @ t={Time})";
    }
}
