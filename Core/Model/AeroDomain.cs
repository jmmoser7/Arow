using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// An auto-sized CFD domain (the air volume around the studied geometry).
    /// Produced by the Geometry/Domain components and consumed by meshing.
    /// </summary>
    public sealed class AeroDomain
    {
        public DomainKind Kind { get; set; } = DomainKind.Box;

        /// <summary>The closed boundary of the domain (box or cylinder) as a Brep.</summary>
        public Brep Boundary { get; set; }

        /// <summary>Axis-aligned bounds of the domain.</summary>
        public BoundingBox Bounds { get; set; }

        /// <summary>Bounds of the input geometry (buildings) the domain was sized from.</summary>
        public BoundingBox GeometryBounds { get; set; }

        /// <summary>Ground reference plane (z-level for the floor patch).</summary>
        public Plane GroundPlane { get; set; } = Plane.WorldXY;

        /// <summary>For cylindrical "turntable" domains: rotation axis used to reuse one mesh per wind direction.</summary>
        public Line? TurntableAxis { get; set; }

        /// <summary>Frontal blockage ratio (projected geometry area / domain inlet area). Best practice &lt; ~3%.</summary>
        public double BlockageRatio { get; set; }

        /// <summary>Best-practice padding factors actually applied (upstream, downstream, lateral, top), in geometry-height multiples.</summary>
        public double[] PaddingFactors { get; set; }

        /// <summary>Non-fatal advisories (e.g. high blockage, geometry near origin).</summary>
        public List<string> Warnings { get; } = new List<string>();

        public override string ToString()
            => $"AeroDomain({Kind}, blockage {BlockageRatio:P1}, {Warnings.Count} warnings)";
    }
}
