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
            var plane = new Plane(origin, lateral, flow);
            plane.Origin = origin + flow * minFlow + lateral * minLat + Vector3d.ZAxis * minZ;

            var width = maxLat - minLat;
            var length = maxFlow - minFlow;
            var height = maxZ - minZ;
            var intervalX = new Interval(0, width);
            var intervalY = new Interval(0, length);
            var intervalZ = new Interval(0, height);
            return new Box(plane, intervalX, intervalY, intervalZ).ToBrep();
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

        public static double ReadOptionalNumber(AeroGH.Core.AeroComponentBase component, IGH_DataAccess da,
            string name, double fallback)
        {
            double value = fallback;
            if (component.InputHasData(name))
                component.GetData(da, name, ref value);
            return value;
        }

        private static double Dot(Vector3d axis, Point3d pt)
            => axis.X * pt.X + axis.Y * pt.Y + axis.Z * pt.Z;
    }
}
