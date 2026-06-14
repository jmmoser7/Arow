using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Rhino.Geometry;
using AeroGH.Core.Model;

namespace AeroGH.Components.Visualization
{
    internal static class VisualizationHelpers
    {
        private const int IdwNeighbors = 6;
        private const double IdwPower = 2.0;

        public static double EstimateSpacing(FieldResult field)
        {
            if (field == null || field.Count < 2) return 1.0;

            var spacing = double.MaxValue;
            var step = Math.Max(1, field.Count / 50);
            for (var i = 0; i < field.Count; i += step)
            {
                var pi = field.Points[i];
                for (var j = i + step; j < field.Count; j += step)
                {
                    var d = pi.DistanceTo(field.Points[j]);
                    if (d > Rhino.RhinoMath.SqrtEpsilon && d < spacing)
                        spacing = d;
                }
            }

            return spacing < double.MaxValue ? spacing : 1.0;
        }

        /// <summary>
        /// Inverse-distance weighted vector interpolation from scattered samples.
        /// Falls back to nearest neighbour when all weights vanish.
        /// </summary>
        public static Vector3d SampleVector(FieldResult field, Point3d point)
        {
            if (field == null || field.Count == 0 || !field.IsVector)
                return Vector3d.Zero;

            var neighbors = NearestIndices(field.Points, point, IdwNeighbors);
            var sumW = 0.0;
            var sum = Vector3d.Zero;

            foreach (var idx in neighbors)
            {
                var d = point.DistanceTo(field.Points[idx]);
                if (d < Rhino.RhinoMath.SqrtEpsilon)
                    return field.Vectors[idx];

                var w = 1.0 / Math.Pow(d, IdwPower);
                sumW += w;
                sum += field.Vectors[idx] * w;
            }

            if (sumW <= 0) return Vector3d.Zero;
            return sum / sumW;
        }

        public static double SampleScalar(FieldResult field, Point3d point)
        {
            if (field == null || field.Count == 0) return 0;

            if (field.IsVector)
                return SampleVector(field, point).Length;

            var neighbors = NearestIndices(field.Points, point, IdwNeighbors);
            var sumW = 0.0;
            var sum = 0.0;

            foreach (var idx in neighbors)
            {
                var d = point.DistanceTo(field.Points[idx]);
                if (d < Rhino.RhinoMath.SqrtEpsilon)
                    return field.Scalars[idx];

                var w = 1.0 / Math.Pow(d, IdwPower);
                sumW += w;
                sum += field.Scalars[idx] * w;
            }

            return sumW > 0 ? sum / sumW : 0;
        }

        private static List<int> NearestIndices(IList<Point3d> points, Point3d query, int count)
        {
            var ranked = new List<(double dist, int index)>(Math.Min(count * 2, points.Count));
            for (var i = 0; i < points.Count; i++)
                ranked.Add((query.DistanceToSquared(points[i]), i));

            ranked.Sort((a, b) => a.dist.CompareTo(b.dist));
            var take = Math.Min(count, ranked.Count);
            var result = new List<int>(take);
            for (var i = 0; i < take; i++)
                result.Add(ranked[i].index);
            return result;
        }

        /// <summary>Classic RK4 streamline step through a steady vector field.</summary>
        public static Point3d Rk4Step(FieldResult field, Point3d position, double stepSize)
        {
            var k1 = SampleVector(field, position);
            var p2 = position + k1 * (stepSize * 0.5);
            var k2 = SampleVector(field, p2);
            var p3 = position + k2 * (stepSize * 0.5);
            var k3 = SampleVector(field, p3);
            var p4 = position + k3 * stepSize;
            var k4 = SampleVector(field, p4);
            var delta = (k1 + k2 * 2 + k3 * 2 + k4) * (stepSize / 6.0);
            return position + delta;
        }

        public static Polyline TraceStreamline(FieldResult field, Point3d seed, double stepSize,
            int maxSteps, BoundingBox bounds, out List<double> speeds)
        {
            speeds = new List<double>();
            var pts = new List<Point3d> { seed };
            var speed0 = SampleVector(field, seed).Length;
            speeds.Add(speed0);

            var current = seed;
            for (var i = 0; i < maxSteps; i++)
            {
                var next = Rk4Step(field, current, stepSize);
                if (!next.IsValid) break;

                if (bounds.IsValid && !bounds.Contains(next))
                    break;

                var speed = SampleVector(field, next).Length;
                if (speed < Rhino.RhinoMath.SqrtEpsilon)
                    break;

                var seg = next - current;
                if (seg.Length < stepSize * 0.01)
                    break;

                pts.Add(next);
                speeds.Add(speed);
                current = next;
            }

            return pts.Count >= 2 ? new Polyline(pts) : null;
        }

        public static Color SpeedColor(double speed, double minSpeed, double maxSpeed)
        {
            var t = 0.5;
            if (maxSpeed > minSpeed)
                t = Math.Max(0, Math.Min(1, (speed - minSpeed) / (maxSpeed - minSpeed)));

            // Blue (slow) -> cyan -> green -> yellow -> red (fast)
            if (t < 0.25)
            {
                var u = t / 0.25;
                return Color.FromArgb(255, 0, (int)(128 + 127 * u), 255);
            }
            if (t < 0.5)
            {
                var u = (t - 0.25) / 0.25;
                return Color.FromArgb(255, 0, 255, (int)(255 * (1 - u)));
            }
            if (t < 0.75)
            {
                var u = (t - 0.5) / 0.25;
                return Color.FromArgb(255, (int)(255 * u), 255, 0);
            }

            var v = (t - 0.75) / 0.25;
            return Color.FromArgb(255, 255, (int)(255 * (1 - v)), 0);
        }

        public static void ComputeDomain(IList<double> values, out double min, out double max)
        {
            min = 0;
            max = 1;
            if (values == null || values.Count == 0) return;

            min = values.Min();
            max = values.Max();
            if (max <= min) max = min + 1.0;
        }

        public sealed class LegendSpec
        {
            public List<Color> Colors { get; } = new List<Color>();
            public List<string> Labels { get; } = new List<string>();
            public double Min { get; set; }
            public double Max { get; set; }
        }

        public static LegendSpec BuildLegend(string preset, IList<double> values, int steps)
        {
            steps = Math.Max(2, steps);
            ComputeDomain(values, out var min, out var max);

            var key = (preset ?? "velocity").Trim().ToLowerInvariant();
            switch (key)
            {
                case "pressure":
                case "p":
                    return BuildPressureLegend(min, max, steps);
                case "comfort":
                case "pedestrian":
                    return BuildComfortLegend();
                default:
                    return BuildVelocityLegend(min, max, steps);
            }
        }

        private static LegendSpec BuildVelocityLegend(double min, double max, int steps)
        {
            var spec = new LegendSpec { Min = min, Max = max };
            for (var i = 0; i < steps; i++)
            {
                var t = i / (double)(steps - 1);
                var value = min + (max - min) * t;
                spec.Colors.Add(SpeedColor(value, min, max));
                spec.Labels.Add($"{value:F2} m/s");
            }
            return spec;
        }

        private static LegendSpec BuildPressureLegend(double min, double max, int steps)
        {
            var spec = new LegendSpec { Min = min, Max = max };
            for (var i = 0; i < steps; i++)
            {
                var t = i / (double)(steps - 1);
                var value = min + (max - min) * t;
                // Low (suction) blue -> neutral white -> high (stagnation) red
                Color color;
                if (t < 0.5)
                {
                    var u = t / 0.5;
                    var g = (int)(255 * u);
                    color = Color.FromArgb(255, 0, g, 255);
                }
                else
                {
                    var u = (t - 0.5) / 0.5;
                    var b = (int)(255 * (1 - u));
                    color = Color.FromArgb(255, 255, (int)(255 * (1 - u)), b);
                }

                spec.Colors.Add(color);
                spec.Labels.Add($"{value:F1} Pa");
            }
            return spec;
        }

        /// <summary>Lawson-style pedestrian comfort speed bins (m/s).</summary>
        private static LegendSpec BuildComfortLegend()
        {
            var spec = new LegendSpec { Min = 0, Max = 20 };
            var bins = new[]
            {
                (0.0, 4.0, Color.FromArgb(0, 128, 0), "Sitting (long) < 4 m/s"),
                (4.0, 6.0, Color.FromArgb(144, 238, 144), "Sitting (short) 4–6 m/s"),
                (6.0, 8.0, Color.FromArgb(255, 255, 0), "Standing 6–8 m/s"),
                (8.0, 10.0, Color.FromArgb(255, 165, 0), "Walking 8–10 m/s"),
                (10.0, 15.0, Color.FromArgb(255, 69, 0), "Uncomfortable 10–15 m/s"),
                (15.0, 20.0, Color.FromArgb(139, 0, 0), "Dangerous > 15 m/s"),
            };

            foreach (var bin in bins)
            {
                spec.Colors.Add(bin.Item3);
                spec.Labels.Add(bin.Item4);
            }

            return spec;
        }

        public static Color MapValueToPreset(string preset, double value, double min, double max)
        {
            var key = (preset ?? "velocity").Trim().ToLowerInvariant();
            if (key == "comfort" || key == "pedestrian")
            {
                if (value < 4) return Color.FromArgb(0, 128, 0);
                if (value < 6) return Color.FromArgb(144, 238, 144);
                if (value < 8) return Color.FromArgb(255, 255, 0);
                if (value < 10) return Color.FromArgb(255, 165, 0);
                if (value < 15) return Color.FromArgb(255, 69, 0);
                return Color.FromArgb(139, 0, 0);
            }

            if (key == "pressure" || key == "p")
            {
                var t = max > min ? (value - min) / (max - min) : 0.5;
                t = Math.Max(0, Math.Min(1, t));
                if (t < 0.5)
                {
                    var u = t / 0.5;
                    return Color.FromArgb(0, (int)(255 * u), 255);
                }
                var v = (t - 0.5) / 0.5;
                return Color.FromArgb(255, (int)(255 * (1 - v)), (int)(255 * (1 - v)));
            }

            return SpeedColor(value, min, max);
        }
    }
}
