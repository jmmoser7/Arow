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
        /// Read-only spatial index over a field for fast IDW sampling.
        /// Safe for concurrent reads after construction (used by parallel streamline tracing).
        /// </summary>
        internal sealed class FieldSampler
        {
            private readonly Point3d[] _points;
            private readonly Vector3d[] _vectors;
            private readonly double[] _scalars;
            private readonly bool _isVector;
            private readonly double _invCell;
            private readonly Dictionary<long, int[]> _buckets;
            private readonly int _maxRing;

            private FieldSampler(Point3d[] points, Vector3d[] vectors, double[] scalars,
                bool isVector, double cellSize, Dictionary<long, int[]> buckets, int maxRing)
            {
                _points = points;
                _vectors = vectors;
                _scalars = scalars;
                _isVector = isVector;
                _invCell = 1.0 / cellSize;
                _buckets = buckets;
                _maxRing = maxRing;
            }

            public int Count => _points.Length;
            public bool IsVector => _isVector;

            public static FieldSampler Build(FieldResult field)
            {
                if (field == null || field.Count == 0)
                    throw new ArgumentException("Field must be non-empty.", nameof(field));

                var n = field.Count;
                var points = field.Points.ToArray();
                var vectors = field.IsVector ? field.Vectors.ToArray() : null;
                var scalars = !field.IsVector ? field.Scalars.ToArray() : null;

                var spacing = EstimateSpacing(field);
                if (spacing <= Rhino.RhinoMath.SqrtEpsilon) spacing = 1.0;

                // Cell size ~ 2 spacings keeps neighborhood queries small on CFD grids.
                var cellSize = spacing * 2.0;
                var invCell = 1.0 / cellSize;

                var scratch = new Dictionary<long, List<int>>(n);
                for (var i = 0; i < n; i++)
                {
                    var key = PackKey(Cell(points[i].X, invCell), Cell(points[i].Y, invCell), Cell(points[i].Z, invCell));
                    if (!scratch.TryGetValue(key, out var list))
                    {
                        list = new List<int>(4);
                        scratch[key] = list;
                    }
                    list.Add(i);
                }

                var buckets = new Dictionary<long, int[]>(scratch.Count);
                foreach (var kv in scratch)
                    buckets[kv.Key] = kv.Value.ToArray();

                // Cap ring expansion so pathological queries cannot scan the whole domain.
                var maxRing = Math.Max(2, Math.Min(32, (int)Math.Ceiling(Math.Cbrt(n) / 4.0) + 2));
                return new FieldSampler(points, vectors, scalars, field.IsVector, cellSize, buckets, maxRing);
            }

            public Vector3d SampleVector(Point3d point)
            {
                if (!_isVector || _vectors == null || _points.Length == 0)
                    return Vector3d.Zero;

                var neighbors = new int[IdwNeighbors];
                var found = NearestIndices(point, IdwNeighbors, neighbors);
                if (found == 0) return Vector3d.Zero;

                var sumW = 0.0;
                var sum = Vector3d.Zero;
                for (var i = 0; i < found; i++)
                {
                    var idx = neighbors[i];
                    var d = point.DistanceTo(_points[idx]);
                    if (d < Rhino.RhinoMath.SqrtEpsilon)
                        return _vectors[idx];

                    var w = 1.0 / Math.Pow(d, IdwPower);
                    sumW += w;
                    sum += _vectors[idx] * w;
                }

                return sumW > 0 ? sum / sumW : Vector3d.Zero;
            }

            public double SampleScalar(Point3d point)
            {
                if (_points.Length == 0) return 0;
                if (_isVector) return SampleVector(point).Length;

                var neighbors = new int[IdwNeighbors];
                var found = NearestIndices(point, IdwNeighbors, neighbors);
                if (found == 0) return 0;

                var sumW = 0.0;
                var sum = 0.0;
                for (var i = 0; i < found; i++)
                {
                    var idx = neighbors[i];
                    var d = point.DistanceTo(_points[idx]);
                    if (d < Rhino.RhinoMath.SqrtEpsilon)
                        return _scalars[idx];

                    var w = 1.0 / Math.Pow(d, IdwPower);
                    sumW += w;
                    sum += _scalars[idx] * w;
                }

                return sumW > 0 ? sum / sumW : 0;
            }

            public Point3d Rk4Step(Point3d position, double stepSize)
            {
                var k1 = SampleVector(position);
                var p2 = position + k1 * (stepSize * 0.5);
                var k2 = SampleVector(p2);
                var p3 = position + k2 * (stepSize * 0.5);
                var k3 = SampleVector(p3);
                var p4 = position + k3 * stepSize;
                var k4 = SampleVector(p4);
                var delta = (k1 + k2 * 2 + k3 * 2 + k4) * (stepSize / 6.0);
                return position + delta;
            }

            public Polyline TraceStreamline(Point3d seed, double stepSize, int maxSteps,
                BoundingBox bounds, out List<double> speeds)
            {
                speeds = new List<double>(Math.Max(8, maxSteps / 4));
                var pts = new List<Point3d>(Math.Max(8, maxSteps / 4)) { seed };

                var v0 = SampleVector(seed);
                var speed0 = v0.Length;
                speeds.Add(speed0);
                if (speed0 < Rhino.RhinoMath.SqrtEpsilon)
                    return null;

                var current = seed;
                for (var i = 0; i < maxSteps; i++)
                {
                    var next = Rk4Step(current, stepSize);
                    if (!next.IsValid) break;

                    if (bounds.IsValid && !bounds.Contains(next))
                        break;

                    var velocity = SampleVector(next);
                    var speed = velocity.Length;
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

            private int NearestIndices(Point3d query, int count, int[] result)
            {
                count = Math.Min(count, result.Length);
                if (count <= 0 || _points.Length == 0) return 0;
                if (_points.Length <= count)
                {
                    // Degenerate tiny field: return every index sorted by distance.
                    var all = new (double dist, int index)[_points.Length];
                    for (var i = 0; i < _points.Length; i++)
                        all[i] = (query.DistanceToSquared(_points[i]), i);
                    Array.Sort(all, (a, b) => a.dist.CompareTo(b.dist));
                    for (var i = 0; i < all.Length; i++)
                        result[i] = all[i].index;
                    return all.Length;
                }

                var cx = Cell(query.X, _invCell);
                var cy = Cell(query.Y, _invCell);
                var cz = Cell(query.Z, _invCell);

                // Keep a fixed-size worst-of-best heap: (distSq, index).
                var bestDist = new double[count];
                var bestIdx = new int[count];
                var filled = 0;
                var worst = double.PositiveInfinity;

                for (var ring = 0; ring <= _maxRing; ring++)
                {
                    var foundInRing = false;
                    for (var dx = -ring; dx <= ring; dx++)
                    for (var dy = -ring; dy <= ring; dy++)
                    for (var dz = -ring; dz <= ring; dz++)
                    {
                        if (ring > 0 && Math.Max(Math.Max(Math.Abs(dx), Math.Abs(dy)), Math.Abs(dz)) != ring)
                            continue;

                        if (!_buckets.TryGetValue(PackKey(cx + dx, cy + dy, cz + dz), out var bucket))
                            continue;

                        foundInRing = true;
                        for (var b = 0; b < bucket.Length; b++)
                        {
                            var idx = bucket[b];
                            var d = query.DistanceToSquared(_points[idx]);
                            if (filled < count)
                            {
                                bestDist[filled] = d;
                                bestIdx[filled] = idx;
                                filled++;
                                if (filled == count)
                                    worst = MaxValue(bestDist);
                            }
                            else if (d < worst)
                            {
                                var wi = IndexOfMax(bestDist);
                                bestDist[wi] = d;
                                bestIdx[wi] = idx;
                                worst = MaxValue(bestDist);
                            }
                        }
                    }

                    // Once k neighbors are in hand, one extra ring is enough for IDW on
                    // roughly-uniform CFD grids without scanning the whole domain.
                    if (filled == count && ring >= 1)
                        break;

                    if (!foundInRing && filled == count)
                        break;
                }

                if (filled == 0) return 0;

                // Sort the compact best set by distance for stable IDW.
                var order = new (double dist, int index)[filled];
                for (var i = 0; i < filled; i++)
                    order[i] = (bestDist[i], bestIdx[i]);
                Array.Sort(order, (a, b) => a.dist.CompareTo(b.dist));
                for (var i = 0; i < filled; i++)
                    result[i] = order[i].index;
                return filled;
            }

            private static int Cell(double coord, double invCell)
                => (int)Math.Floor(coord * invCell);

            private static long PackKey(int ix, int iy, int iz)
            {
                // 21 bits per axis — enough for typical CFD domains at cell sizes above mm.
                unchecked
                {
                    return ((long)(ix & 0x1FFFFF) << 42)
                         | ((long)(iy & 0x1FFFFF) << 21)
                         | (long)(iz & 0x1FFFFF);
                }
            }

            private static double MaxValue(double[] values)
            {
                var m = values[0];
                for (var i = 1; i < values.Length; i++)
                    if (values[i] > m) m = values[i];
                return m;
            }

            private static int IndexOfMax(double[] values)
            {
                var mi = 0;
                var m = values[0];
                for (var i = 1; i < values.Length; i++)
                {
                    if (values[i] > m)
                    {
                        m = values[i];
                        mi = i;
                    }
                }
                return mi;
            }
        }

        /// <summary>
        /// Inverse-distance weighted vector interpolation from scattered samples.
        /// Falls back to nearest neighbour when all weights vanish.
        /// </summary>
        public static Vector3d SampleVector(FieldResult field, Point3d point)
        {
            if (field == null || field.Count == 0 || !field.IsVector)
                return Vector3d.Zero;

            // One-shot path: build a sampler so callers (and tests) stay correct without
            // paying the old O(N log N) full-sort neighbour search.
            return FieldSampler.Build(field).SampleVector(point);
        }

        public static double SampleScalar(FieldResult field, Point3d point)
        {
            if (field == null || field.Count == 0) return 0;
            return FieldSampler.Build(field).SampleScalar(point);
        }

        /// <summary>Classic RK4 streamline step through a steady vector field.</summary>
        public static Point3d Rk4Step(FieldResult field, Point3d position, double stepSize)
        {
            if (field == null || field.Count == 0 || !field.IsVector)
                return position;
            return FieldSampler.Build(field).Rk4Step(position, stepSize);
        }

        public static Polyline TraceStreamline(FieldResult field, Point3d seed, double stepSize,
            int maxSteps, BoundingBox bounds, out List<double> speeds)
        {
            if (field == null || field.Count == 0 || !field.IsVector)
            {
                speeds = new List<double>();
                return null;
            }

            return FieldSampler.Build(field).TraceStreamline(seed, stepSize, maxSteps, bounds, out speeds);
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
