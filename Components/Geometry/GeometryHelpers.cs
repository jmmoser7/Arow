using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;

namespace AeroGH.Components.Geometry
{
    internal static class GeometryHelpers
    {
        /// <summary>
        /// Meteorological wind FROM direction in degrees (0 = from +Y / North, 90 = from +X / East).
        /// Returns the unit flow vector (where the wind goes): 0 → −Y, 90 → −X.
        /// </summary>
        public static Vector3d FlowDirection(double directionDegrees)
        {
            var rad = directionDegrees * Math.PI / 180.0;
            var v = new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0.0);
            if (!v.Unitize()) v = -Vector3d.YAxis;
            return v;
        }

        /// <summary>
        /// Wind frame for a domain: X along the flow (downwind from the upstream face), Y lateral,
        /// Z up. <paramref name="basePlane"/> defines "up" (its normal) and the datum for the
        /// meteorological angle, so rotating that plane rotates the domain Brep, the analysis
        /// region, and the wind vector together rather than locking wind to world XY.
        /// </summary>
        public static Plane WindFrame(Plane basePlane, double directionDegrees)
        {
            var up = basePlane.ZAxis;
            if (!up.Unitize()) up = Vector3d.ZAxis;

            // Direction 0 means wind FROM the base plane's +Y, so the air travels along -Y.
            var rad = directionDegrees * Math.PI / 180.0;
            var flow = -Math.Sin(rad) * basePlane.XAxis - Math.Cos(rad) * basePlane.YAxis;
            if (!flow.Unitize()) flow = -basePlane.YAxis;

            var lateral = Vector3d.CrossProduct(up, flow);
            if (!lateral.Unitize()) lateral = basePlane.XAxis;

            // X x Y = flow x (up x flow) = up, so the box grows upward from its base.
            return new Plane(basePlane.Origin, flow, lateral);
        }

        /// <summary>
        /// Bounds of <paramref name="geometry"/> expressed in <paramref name="frame"/> coordinates.
        /// Tighter than transforming a world bounding box, which is what makes an off-axis wind
        /// direction cost no more cells than an on-axis one.
        /// </summary>
        public static BoundingBox BoundsInFrame(IEnumerable<GeometryBase> geometry, Plane frame)
        {
            var toFrame = Transform.ChangeBasis(Plane.WorldXY, frame);
            var box = BoundingBox.Empty;
            foreach (var g in geometry)
            {
                if (g == null) continue;
                var b = g.GetBoundingBox(toFrame);
                if (b.IsValid)
                    box = box.IsValid ? BoundingBox.Union(box, b) : b;
            }
            return box;
        }

        public static bool TryCollectGeometry(IGH_DataAccess da, AeroGH.Core.AeroComponentBase component,
            string inputName, List<GeometryBase> geometry)
        {
            geometry.Clear();
            var goos = new List<IGH_Goo>();
            if (!component.GetDataList(da, inputName, goos) || goos.Count == 0)
                return false;

            foreach (var goo in goos)
            {
                if (goo == null) continue;
                var geom = GH_Convert.ToGeometryBase(goo);
                if (geom != null)
                    geometry.Add(geom);
            }

            return geometry.Count > 0;
        }

        public static BoundingBox CombinedBounds(IEnumerable<GeometryBase> geometry)
        {
            var bbox = BoundingBox.Empty;
            foreach (var g in geometry)
            {
                var b = g.GetBoundingBox(true);
                if (b.IsValid)
                    bbox = bbox.IsValid ? BoundingBox.Union(bbox, b) : b;
            }
            return bbox;
        }

        /// <summary>
        /// Frontal blockage using the geometry envelope projected onto the lateral-vertical plane
        /// normal to flow (conservative axis-aligned silhouette in the wind-aligned frame).
        /// </summary>
        public static double ComputeBlockageRatio(BoundingBox geometryBounds, double groundZ,
            Vector3d flow, double inletCrossSectionArea)
        {
            if (!geometryBounds.IsValid || inletCrossSectionArea <= Rhino.RhinoMath.ZeroTolerance)
                return 0.0;

            var lateral = Vector3d.CrossProduct(Vector3d.ZAxis, flow);
            if (!lateral.Unitize())
                lateral = Vector3d.XAxis;

            ProjectExtents(geometryBounds, flow, lateral, groundZ,
                out _, out _, out var minLat, out var maxLat, out _, out var maxZ);

            var frontalArea = Math.Max(0.0, maxLat - minLat) * Math.Max(0.0, maxZ - groundZ);
            return frontalArea / inletCrossSectionArea;
        }

        public static void ProjectExtents(BoundingBox bbox, Vector3d flow, Vector3d lateral, double groundZ,
            out double minFlow, out double maxFlow, out double minLat, out double maxLat,
            out double minZ, out double maxZ)
        {
            minFlow = double.MaxValue;
            maxFlow = double.MinValue;
            minLat = double.MaxValue;
            maxLat = double.MinValue;
            minZ = double.MaxValue;
            maxZ = double.MinValue;

            if (!bbox.IsValid) return;

            foreach (var pt in bbox.GetCorners())
            {
                var f = Dot(flow, pt);
                var l = Dot(lateral, pt);
                minFlow = Math.Min(minFlow, f);
                maxFlow = Math.Max(maxFlow, f);
                minLat = Math.Min(minLat, l);
                maxLat = Math.Max(maxLat, l);
                minZ = Math.Min(minZ, pt.Z);
                maxZ = Math.Max(maxZ, pt.Z);
            }

            if (groundZ > minZ && groundZ < maxZ)
                minZ = groundZ;
        }

        public static Brep BuildOrientedBox(Point3d origin, Vector3d flow, Vector3d lateral,
            double minFlow, double maxFlow, double minLat, double maxLat, double minZ, double maxZ)
        {
            // X=flow, Y=lateral => Z = flow × lateral.
            // When lateral = WorldZ × flow this yields +WorldZ, so height grows upward.
            // (X=lateral, Y=flow previously produced Z=−WorldZ and buried the domain below ground.)
            var plane = new Plane(origin, flow, lateral);
            plane.Origin = origin + flow * minFlow + lateral * minLat + Vector3d.ZAxis * minZ;

            var length = maxFlow - minFlow;
            var width = maxLat - minLat;
            var height = maxZ - minZ;
            var intervalX = new Interval(0, length);
            var intervalY = new Interval(0, width);
            var intervalZ = new Interval(0, height);
            return new Box(plane, intervalX, intervalY, intervalZ).ToBrep();
        }

        /// <summary>
        /// True when <paramref name="inner"/> lies inside <paramref name="outer"/> on all axes
        /// (inclusive), within <paramref name="tol"/>.
        /// </summary>
        public static bool BoundsContain(BoundingBox outer, BoundingBox inner, double tol = 1e-6)
        {
            if (!outer.IsValid || !inner.IsValid) return false;
            return outer.Min.X <= inner.Min.X + tol
                && outer.Max.X >= inner.Max.X - tol
                && outer.Min.Y <= inner.Min.Y + tol
                && outer.Max.Y >= inner.Max.Y - tol
                && outer.Min.Z <= inner.Min.Z + tol
                && outer.Max.Z >= inner.Max.Z - tol;
        }

        public static void AppendEnclosureWarning(BoundingBox domainBounds, BoundingBox geometryBounds,
            ICollection<string> warnings)
        {
            if (!BoundsContain(domainBounds, geometryBounds))
                warnings.Add("Domain does not enclose input geometry (check wind-aligned box construction / ground level).");
        }

        public static void AppendOriginWarning(BoundingBox geometryBounds, ICollection<string> warnings,
            double threshold = 10000.0)
        {
            if (!geometryBounds.IsValid) return;
            var center = geometryBounds.Center;
            if (center.DistanceTo(Point3d.Origin) > threshold)
                warnings.Add("Geometry is far from the world origin; consider re-basing near (0,0,0) before meshing.");
        }

        public static void AppendBlockageWarning(double blockageRatio, ICollection<string> warnings,
            double limit = 0.03)
        {
            if (blockageRatio > limit)
                warnings.Add($"Frontal blockage {blockageRatio:P1} exceeds best-practice limit (~{limit:P0}). Enlarge upstream/lateral padding.");
        }

        /// <summary>
        /// Directional blockage from Blocken (2015). A wide, low building can satisfy the 3%
        /// frontal limit and every height-multiple clearance and still be accelerated by the
        /// side walls, because the frontal ratio averages the two directions. Checking width
        /// and height separately against 17% catches that case (0.17² ≈ 3%).
        /// </summary>
        public static void AppendDirectionalBlockageWarnings(double lateralRatio, double verticalRatio,
            ICollection<string> warnings, double limit = 0.17)
        {
            if (lateralRatio > limit)
                warnings.Add($"Geometry spans {lateralRatio:P0} of the domain width (limit ~{limit:P0}). " +
                             "Widen the lateral padding; the side walls are accelerating the flow.");
            if (verticalRatio > limit)
                warnings.Add($"Geometry spans {verticalRatio:P0} of the domain height (limit ~{limit:P0}). " +
                             "Raise the top padding.");
        }

        public static double ReadOptionalNumber(AeroGH.Core.AeroComponentBase component, IGH_DataAccess da,
            string name, double fallback)
        {
            // Ask the parameter, rather than checking for a wire. A collapsed input that the
            // user revealed and typed a number into has no source but does have data, and
            // silently ignoring it is exactly the black-box behaviour these inputs exist to
            // remove.
            double value = fallback;
            return component.GetData(da, name, ref value) ? value : fallback;
        }

        private static double Dot(Vector3d axis, Point3d pt)
            => axis.X * pt.X + axis.Y * pt.Y + axis.Z * pt.Z;
    }
}
