using System;
using Rhino.Geometry;

namespace AeroGH.Core
{
    /// <summary>
    /// Small vector helpers written in managed code.
    ///
    /// RhinoCommon implements some of these by calling into Rhino's native library, which
    /// means any code path that uses them can only run with Rhino loaded. Normalizing a
    /// vector and projecting a point onto an axis do not need a P/Invoke, and keeping them
    /// managed is what lets the case-writing logic be exercised outside Rhino.
    /// </summary>
    public static class GeometryMath
    {
        /// <summary>
        /// Scale a vector to unit length, returning false (and leaving it untouched) when it
        /// is too short to have a direction. Managed equivalent of <c>Vector3d.Unitize</c>.
        /// </summary>
        public static bool TryNormalize(ref Vector3d v)
        {
            var length = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            if (length < 1e-12 || double.IsNaN(length) || double.IsInfinity(length))
                return false;

            v = new Vector3d(v.X / length, v.Y / length, v.Z / length);
            return true;
        }

        /// <summary>Unit vector in the same direction, or <paramref name="fallback"/> if there is none.</summary>
        public static Vector3d Normalized(Vector3d v, Vector3d fallback)
            => TryNormalize(ref v) ? v : fallback;

        /// <summary>
        /// Coordinate of a point along a frame axis, measured from the frame origin. For an
        /// orthonormal frame this is what a change of basis would give, without the matrix.
        /// </summary>
        public static double ProjectOntoAxis(Point3d point, Point3d origin, Vector3d axis)
        {
            var d = point - origin;
            return d.X * axis.X + d.Y * axis.Y + d.Z * axis.Z;
        }
    }
}
