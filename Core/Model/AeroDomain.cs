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

        /// <summary>
        /// The wind frame the domain was built in: X along the flow (downwind from the
        /// upstream face), Y lateral, Z up. Set for both box and cylindrical domains so
        /// rotating the Base Plane rotates the analysis wind with the geometry. Null when
        /// the domain is only known as an axis-aligned box, in which case <see cref="Bounds"/>
        /// is the domain. Oriented box meshing also needs <see cref="LocalExtents"/>.
        /// </summary>
        public Plane? Frame { get; set; }

        /// <summary>Extents along Frame X / Y / Z. Meaningless without <see cref="Frame"/>.</summary>
        public Interval[] LocalExtents { get; set; }

        public bool IsOriented => Frame.HasValue && LocalExtents != null && LocalExtents.Length == 3;

        /// <summary>
        /// The eight corners in blockMesh hex order: the base ring counter-clockwise seen
        /// from below, then the top ring. Falls back to <see cref="Bounds"/> when the domain
        /// carries no frame.
        /// </summary>
        public Point3d[] Corners()
        {
            if (!IsOriented)
            {
                var b = Bounds;
                return new[]
                {
                    new Point3d(b.Min.X, b.Min.Y, b.Min.Z),
                    new Point3d(b.Max.X, b.Min.Y, b.Min.Z),
                    new Point3d(b.Max.X, b.Max.Y, b.Min.Z),
                    new Point3d(b.Min.X, b.Max.Y, b.Min.Z),
                    new Point3d(b.Min.X, b.Min.Y, b.Max.Z),
                    new Point3d(b.Max.X, b.Min.Y, b.Max.Z),
                    new Point3d(b.Max.X, b.Max.Y, b.Max.Z),
                    new Point3d(b.Min.X, b.Max.Y, b.Max.Z),
                };
            }

            var f = Frame.Value;
            var x = LocalExtents[0];
            var y = LocalExtents[1];
            var z = LocalExtents[2];
            return new[]
            {
                f.PointAt(x.T0, y.T0, z.T0),
                f.PointAt(x.T1, y.T0, z.T0),
                f.PointAt(x.T1, y.T1, z.T0),
                f.PointAt(x.T0, y.T1, z.T0),
                f.PointAt(x.T0, y.T0, z.T1),
                f.PointAt(x.T1, y.T0, z.T1),
                f.PointAt(x.T1, y.T1, z.T1),
                f.PointAt(x.T0, y.T1, z.T1),
            };
        }

        /// <summary>Bounds of the input geometry (buildings) the domain was sized from.</summary>
        public BoundingBox GeometryBounds { get; set; }

        /// <summary>Ground reference plane (z-level for the floor patch).</summary>
        public Plane GroundPlane { get; set; } = Plane.WorldXY;

        /// <summary>For cylindrical "turntable" domains: rotation axis used to reuse one mesh per wind direction.</summary>
        public Line? TurntableAxis { get; set; }

        /// <summary>Frontal blockage ratio (projected geometry area / domain inlet area). Best practice &lt; ~3%.</summary>
        public double BlockageRatio { get; set; }

        /// <summary>
        /// Best-practice padding factors actually applied, in building-height multiples,
        /// ordered upstream, downstream, left, right, top, below.
        /// </summary>
        public double[] PaddingFactors { get; set; }

        /// <summary>Building height the padding factors were multiplied by (roof above ground).</summary>
        public double BuildingHeight { get; set; }

        /// <summary>Non-fatal advisories (e.g. high blockage, geometry near origin).</summary>
        public List<string> Warnings { get; } = new List<string>();

        public override string ToString()
            => $"AeroDomain({Kind}, blockage {BlockageRatio:P1}, {Warnings.Count} warnings)";
    }
}
