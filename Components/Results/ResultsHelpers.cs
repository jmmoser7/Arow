using System;
using System.Collections.Generic;
using System.Drawing;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    internal static class ResultsHelpers
    {
        public static bool TryResolveProvider(CaseHandle caseHandle, AeroComponentBase owner,
            out ISolverProvider provider)
        {
            provider = null;
            if (caseHandle == null)
            {
                owner.ReportUnusableInput("Case", "Case could not be read as a CFD case.");
                return false;
            }

            provider = SolverRegistry.Get(caseHandle.Engine);
            if (provider == null)
            {
                owner.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"No solver provider registered for {caseHandle.Engine}.");
                return false;
            }

            // Do NOT call provider.IsAvailable here. Results components only need to read
            // case files from disk; probing WSL/blueCFD would block the UI thread and would
            // incorrectly refuse valid result folders when the solver is not installed.

            // A case that never solved has nothing to read. Say so plainly instead of
            // letting the field reader fail with a missing-file message.
            if (!caseHandle.Solved && caseHandle.Times.Count == 0)
            {
                owner.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "This case has no results yet. Run the solver component first, " +
                    "then check its Status output.");
                return false;
            }

            return true;
        }

        public static double ReadOptionalTime(AeroComponentBase owner, IGH_DataAccess da,
            string name, CaseHandle caseHandle)
        {
            double time = caseHandle?.LatestTime ?? 0.0;
            if (owner.InputHasData(name))
                owner.GetData(da, name, ref time);
            return time;
        }

        public static string ReadOptionalField(AeroComponentBase owner, IGH_DataAccess da,
            string name, string fallback)
        {
            var value = fallback;
            if (owner.InputHasData(name))
                owner.GetData(da, name, ref value);
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        public static List<double> ExtractValues(FieldResult field)
        {
            var values = new List<double>();
            if (field == null) return values;

            if (field.IsVector)
            {
                foreach (var v in field.Vectors)
                    values.Add(v.Length);
            }
            else
            {
                values.AddRange(field.Scalars);
            }

            return values;
        }

        public static Color ValueToBlueRed(double value, double min, double max)
        {
            var t = 0.5;
            if (max > min)
                t = Math.Max(0, Math.Min(1, (value - min) / (max - min)));

            var r = (int)(255 * t);
            var b = (int)(255 * (1.0 - t));
            return Color.FromArgb(255, r, 0, b);
        }

        public static void ApplyVertexColors(Mesh mesh, IList<double> values)
        {
            if (mesh == null || values == null || values.Count == 0) return;

            var min = double.MaxValue;
            var max = double.MinValue;
            foreach (var v in values)
            {
                if (v < min) min = v;
                if (v > max) max = v;
            }
            if (max <= min) max = min + 1.0;

            mesh.VertexColors.Clear();
            for (var i = 0; i < mesh.Vertices.Count && i < values.Count; i++)
                mesh.VertexColors.SetColor(i, ValueToBlueRed(values[i], min, max));
        }

        /// <summary>
        /// Builds a rectangular grid on a plane clipped to a bounding box.
        /// Returns sample points row-major (u then v).
        /// </summary>
        public static List<Point3d> BuildPlaneGrid(Plane plane, BoundingBox bounds, int resolution,
            out int cols, out int rows)
        {
            cols = Math.Max(2, resolution);
            rows = Math.Max(2, resolution);
            var points = new List<Point3d>(cols * rows);

            if (!bounds.IsValid)
            {
                var half = 10.0;
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        var u = (c / (double)(cols - 1) - 0.5) * 2.0 * half;
                        var v = (r / (double)(rows - 1) - 0.5) * 2.0 * half;
                        points.Add(plane.PointAt(u, v));
                    }
                }
                return points;
            }

            var corners = bounds.GetCorners();
            var minU = double.MaxValue;
            var maxU = double.MinValue;
            var minV = double.MaxValue;
            var maxV = double.MinValue;

            foreach (var corner in corners)
            {
                if (!plane.ClosestParameter(corner, out var u, out var v))
                    continue;
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            if (maxU <= minU || maxV <= minV)
            {
                var center = bounds.Center;
                plane.ClosestParameter(center, out minU, out minV);
                maxU = minU + 1.0;
                maxV = minV + 1.0;
            }

            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var u = minU + (maxU - minU) * c / (cols - 1);
                    var v = minV + (maxV - minV) * r / (rows - 1);
                    points.Add(plane.PointAt(u, v));
                }
            }

            return points;
        }

        public static Mesh BuildGridMesh(IList<Point3d> gridPoints, int cols, int rows)
        {
            var mesh = new Mesh();
            foreach (var pt in gridPoints)
                mesh.Vertices.Add(pt);

            for (var r = 0; r < rows - 1; r++)
            {
                for (var c = 0; c < cols - 1; c++)
                {
                    var i0 = r * cols + c;
                    var i1 = i0 + 1;
                    var i2 = i0 + cols;
                    var i3 = i2 + 1;
                    mesh.Faces.AddFace(i0, i1, i3, i2);
                }
            }

            mesh.Normals.ComputeNormals();
            mesh.Compact();
            return mesh;
        }

        public static string VerdictText(ConvergenceVerdict verdict, Residuals residuals)
        {
            if (!string.IsNullOrWhiteSpace(residuals?.Message))
                return residuals.Message;

            switch (verdict)
            {
                case ConvergenceVerdict.Converged:
                    return "Converged: all residuals below threshold.";
                case ConvergenceVerdict.Converging:
                    return "Still converging: residuals decreasing.";
                case ConvergenceVerdict.Stalled:
                    return "Stalled: residuals plateaued above threshold.";
                case ConvergenceVerdict.Diverged:
                    return "Diverged: residuals growing or non-physical.";
                default:
                    return "Unknown convergence state.";
            }
        }
    }
}
