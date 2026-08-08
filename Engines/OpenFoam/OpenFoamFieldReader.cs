using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.OpenFoam
{
    internal static class OpenFoamFieldReader
    {
        private static readonly Regex ResidualLine = new Regex(
            @"Solving for (\w+),\s*Initial residual = ([0-9.eE+\-]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static void ParseResidualLine(string line, Residuals residuals)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            var m = ResidualLine.Match(line);
            if (!m.Success) return;

            if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
            {
                residuals.Append(m.Groups[1].Value, val);
                residuals.Iterations = Math.Max(residuals.Iterations, residuals.Series.Values.Max(l => l.Count));
            }
        }

        public static ConvergenceVerdict EvaluateVerdict(Residuals residuals, double criterion)
        {
            var worst = residuals.WorstLatest();
            if (!worst.HasValue)
                return ConvergenceVerdict.Unknown;

            if (double.IsNaN(worst.Value) || double.IsInfinity(worst.Value))
                return ConvergenceVerdict.Diverged;

            if (worst.Value <= criterion)
                return ConvergenceVerdict.Converged;

            // Diverged means the residuals grew, not merely that they are still large.
            // A run that is simply short of the criterion is "converging", and calling it
            // diverged sends the user hunting for a modelling fault that is not there.
            foreach (var series in residuals.Series.Values)
            {
                if (series.Count < 10) continue;
                var best = series.Min();
                if (best > 0 && series[series.Count - 1] > best * 100.0)
                    return ConvergenceVerdict.Diverged;
            }

            // Stalled: the tail stopped moving relative to its own magnitude.
            var stalled = true;
            foreach (var series in residuals.Series.Values)
            {
                if (series.Count < 20) { stalled = false; break; }
                var tail = series.Skip(series.Count - 20).ToList();
                var max = tail.Max();
                if (max <= 0) continue;
                if ((max - tail.Min()) / max > 0.05) { stalled = false; break; }
            }

            return stalled ? ConvergenceVerdict.Stalled : ConvergenceVerdict.Converging;
        }

        public static long ParseCellCount(string log)
        {
            if (string.IsNullOrEmpty(log)) return 0;

            var patterns = new[]
            {
                @"Mesh with\s+(\d+)\s+cells",
                @"nCells:\s*(\d+)",
                @"cells:\s*(\d+)",
                @"Finished meshing with\s+(\d+)\s+cells",
            };

            foreach (var pattern in patterns)
            {
                var m = Regex.Match(log, pattern, RegexOptions.IgnoreCase);
                if (m.Success && long.TryParse(m.Groups[1].Value, out var count))
                    return count;
            }

            return 0;
        }

        public static FieldResult ReadFieldFromCase(
            CaseHandle handle,
            string field,
            double? time,
            IReadOnlyList<Point3d> samplePoints,
            OpenFoamRunner runner,
            CancellationToken cancellation)
        {
            var caseDir = handle.Directory;
            var t = time ?? handle.LatestTime;
            if (t <= 0 && handle.Times.Count > 0)
                t = handle.LatestTime;

            var timeDir = ResolveTimeDirectory(caseDir, t);
            var fieldPath = Path.Combine(timeDir, field);
            if (!File.Exists(fieldPath))
                throw new FileNotFoundException($"Field '{field}' was not found at time {t}.", fieldPath);

            if (samplePoints != null && samplePoints.Count > 0)
                return SampleAtPoints(caseDir, timeDir, field, t, samplePoints, runner, cancellation);

            var internalResult = ReadInternalField(fieldPath, field, t, handle);
            AttachCellCentres(caseDir, timeDir, internalResult, runner, cancellation);
            return internalResult;
        }

        /// <summary>The OpenFOAM post-processing utility; renamed in OpenFOAM 11.</summary>
        private static string PostProcessUtility(OpenFoamRunner runner)
            => OpenFoamDictionaryWriter.UsesSolverModules(runner?.Runtime?.OpenFoamMajorVersion ?? 0)
                ? "foamPostProcess"
                : "postProcess";

        public static void PopulateCaseTimes(CaseHandle handle)
        {
            handle.Times.Clear();
            handle.AvailableFields.Clear();

            if (string.IsNullOrEmpty(handle.Directory) || !Directory.Exists(handle.Directory))
                return;

            foreach (var dir in Directory.GetDirectories(handle.Directory))
            {
                var name = Path.GetFileName(dir);
                if (double.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out var tv))
                    handle.Times.Add(tv);
            }

            handle.Times.Sort();

            var latestDir = handle.Times.Count > 0
                ? Path.Combine(handle.Directory, FormatTime(handle.LatestTime))
                : Path.Combine(handle.Directory, "0");

            if (Directory.Exists(latestDir))
            {
                foreach (var file in Directory.GetFiles(latestDir))
                {
                    var fn = Path.GetFileName(file);
                    if (!fn.StartsWith(".") && !fn.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                        handle.AvailableFields.Add(fn);
                }
            }
        }

        private static FieldResult SampleAtPoints(
            string caseDir,
            string timeDir,
            string field,
            double time,
            IReadOnlyList<Point3d> samplePoints,
            OpenFoamRunner runner,
            CancellationToken cancellation)
        {
            var fieldPath = Path.Combine(timeDir, field);
            var isVector = IsVectorField(fieldPath);
            var utility = PostProcessUtility(runner);

            WriteSampleDict(caseDir, samplePoints, field);

            var result = runner.Run(caseDir, $"{utility} -func sample -time {FormatTime(time)}",
                                    NullProgressSink.Instance, cancellation, utility + " sample");
            if (result.Cancelled)
                cancellation.ThrowIfCancellationRequested();

            // The set writer puts results under postProcessing/<function>/<time>/<set>.xy.
            // It silently drops points it cannot interpolate — typically ones sitting exactly
            // on a domain face or inside a building — so the rows that come back are matched
            // to the requested points by coordinate rather than by position in the file.
            var rawPath = FindSampleOutput(caseDir, time);
            TryParseSampleFile(rawPath, field, time, isVector, out var sampled);

            var final = new FieldResult
            {
                FieldName = field,
                Time = time,
                IsVector = isVector,
                Canonical = InferKind(field),
            };

            var missing = MatchSampledPoints(sampled, samplePoints, final);
            if (missing.Count == 0)
            {
                final.Bounds = new BoundingBox(final.Points);
                return final;
            }

            // Only the leftovers need the nearest-cell path, and that path needs real
            // coordinates: without them every point would resolve to the same cell and the
            // component would report one value repeated, which reads as a plausible result.
            var internalResult = ReadInternalField(fieldPath, field, time, null);
            if (!AttachCellCentres(caseDir, timeDir, internalResult, runner, cancellation))
            {
                throw new InvalidOperationException(
                    $"Could not sample '{field}' at the supplied points. " +
                    $"{utility} did not write a sample set and cell centres are unavailable.\n" +
                    (result.CombinedLog ?? string.Empty));
            }

            FillFromNearestCells(internalResult, samplePoints, missing, final);
            final.Bounds = new BoundingBox(final.Points);

            var b = internalResult.Bounds;
            final.Warnings.Add(
                $"{missing.Count} of {samplePoints.Count} points could not be interpolated and were " +
                "given the value of the nearest cell centre. Points exactly on a domain face or " +
                "inside a building are the usual cause." +
                (b.IsValid
                    ? $" Cell centres span ({b.Min.X:0.##},{b.Min.Y:0.##},{b.Min.Z:0.##}) to " +
                      $"({b.Max.X:0.##},{b.Max.Y:0.##},{b.Max.Z:0.##})."
                    : string.Empty));

            return final;
        }

        /// <summary>
        /// Copy interpolated values onto the requested points, in the requested order, and
        /// return the indices that the sampler did not cover.
        /// </summary>
        private static List<int> MatchSampledPoints(
            FieldResult sampled, IReadOnlyList<Point3d> requested, FieldResult target)
        {
            var missing = new List<int>();
            var grid = sampled != null && sampled.Points.Count > 0 ? new PointGrid(sampled.Points) : null;

            // The sampler echoes the coordinates it was given, so anything beyond a hair's
            // breadth is a different point.
            const double tolerance = 1e-6;

            for (var i = 0; i < requested.Count; i++)
            {
                var p = requested[i];
                target.Points.Add(p);

                var hit = grid?.Nearest(p, tolerance) ?? -1;
                if (hit < 0)
                {
                    missing.Add(i);
                    if (target.IsVector) target.Vectors.Add(Vector3d.Unset);
                    else target.Scalars.Add(double.NaN);
                    continue;
                }

                if (target.IsVector) target.Vectors.Add(sampled.Vectors[hit]);
                else target.Scalars.Add(sampled.Scalars[hit]);
            }

            return missing;
        }

        private static void FillFromNearestCells(
            FieldResult cells, IReadOnlyList<Point3d> requested, List<int> missing, FieldResult target)
        {
            if (cells.Points.Count == 0)
                return;

            var grid = new PointGrid(cells.Points);
            foreach (var i in missing)
            {
                var idx = grid.Nearest(requested[i]);
                if (idx < 0) continue;

                if (target.IsVector && idx < cells.Vectors.Count)
                    target.Vectors[i] = cells.Vectors[idx];
                else if (!target.IsVector && idx < cells.Scalars.Count)
                    target.Scalars[i] = cells.Scalars[idx];
            }
        }

        private static bool IsVectorField(string fieldPath)
        {
            try
            {
                return File.Exists(fieldPath)
                    && File.ReadAllText(fieldPath).IndexOf("volVectorField", StringComparison.Ordinal) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private static string FindSampleOutput(string caseDir, double time)
        {
            var root = Path.Combine(caseDir, "postProcessing", "sample");
            if (!Directory.Exists(root))
                return null;

            var exact = Path.Combine(root, FormatTime(time));
            var dir = Directory.Exists(exact)
                ? exact
                : Directory.GetDirectories(root)
                    .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                    .FirstOrDefault();

            return dir == null ? null : Directory.GetFiles(dir, "probes*").FirstOrDefault();
        }

        /// <summary>
        /// Fill <paramref name="result"/>.Points with the mesh cell centres, asking
        /// OpenFOAM to write them if they are not on disk yet. Internal fields carry only
        /// values, so without this every cell sits at the origin.
        /// </summary>
        private static bool AttachCellCentres(
            string caseDir,
            string timeDir,
            FieldResult result,
            OpenFoamRunner runner,
            CancellationToken cancellation)
        {
            var count = result.IsVector ? result.Vectors.Count : result.Scalars.Count;
            if (count == 0)
                return false;

            var centres = LoadCellCentres(caseDir, timeDir, runner, cancellation);
            if (centres == null || centres.Count != count)
                return false;

            result.Points.Clear();
            result.Points.AddRange(centres);
            result.Bounds = new BoundingBox(result.Points);
            return true;
        }

        // Cell centres are the same for every field and every probe of a given mesh, and
        // parsing them costs a multi-megabyte file read. Keyed on the file's write time so a
        // re-mesh invalidates the entry.
        private static readonly object CentreCacheLock = new object();
        private static string _centreCacheKey;
        private static List<Point3d> _centreCache;

        private static List<Point3d> LoadCellCentres(
            string caseDir,
            string timeDir,
            OpenFoamRunner runner,
            CancellationToken cancellation)
        {
            var path = Path.Combine(timeDir, "C");
            if (!File.Exists(path) && runner != null)
            {
                var timeName = Path.GetFileName(timeDir);
                runner.Run(caseDir,
                           $"{PostProcessUtility(runner)} -func writeCellCentres -time {timeName}",
                           NullProgressSink.Instance, cancellation, "writeCellCentres");
            }

            if (!File.Exists(path))
                return null;

            var key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            lock (CentreCacheLock)
            {
                if (_centreCacheKey == key && _centreCache != null)
                    return _centreCache;
            }

            if (!TryParseNonUniformList(File.ReadAllText(path), true, out _, out _, out var vectors))
                return null;

            var centres = new List<Point3d>(vectors.Count);
            foreach (var v in vectors)
                centres.Add(new Point3d(v.X, v.Y, v.Z));

            lock (CentreCacheLock)
            {
                _centreCacheKey = key;
                _centreCache = centres;
            }

            return centres;
        }

        /// <summary>
        /// A uniform voxel index over a point cloud. Scanning every cell centre for every
        /// probe is quadratic — a few hundred probes against a few hundred thousand cells is
        /// tens of millions of distance tests — and the cells are evenly spread, which is
        /// exactly the case a grid handles better than a tree.
        /// </summary>
        private sealed class PointGrid
        {
            private readonly IReadOnlyList<Point3d> _points;
            private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
            private readonly BoundingBox _bounds;
            private readonly double _cell;

            public PointGrid(IReadOnlyList<Point3d> points)
            {
                _points = points;
                _bounds = new BoundingBox(points);

                // Aim for roughly one point per voxel.
                var span = _bounds.Diagonal;
                var volume = Math.Max(span.X, 1e-9) * Math.Max(span.Y, 1e-9) * Math.Max(span.Z, 1e-9);
                _cell = Math.Max(Math.Pow(volume / Math.Max(points.Count, 1), 1.0 / 3.0), 1e-9);

                for (var i = 0; i < points.Count; i++)
                {
                    var key = Key(points[i]);
                    if (!_cells.TryGetValue(key, out var bucket))
                        _cells[key] = bucket = new List<int>(4);
                    bucket.Add(i);
                }
            }

            public BoundingBox Bounds => _bounds;

            /// <summary>
            /// Index of the closest point, or -1 when nothing lies within
            /// <paramref name="maxDistance"/>. Rings of voxels are searched outward, so the
            /// cost is proportional to the local density rather than the cloud size.
            /// </summary>
            public int Nearest(Point3d target, double maxDistance = double.MaxValue)
            {
                var maxRings = maxDistance == double.MaxValue
                    ? MaxRings(target)
                    : (int)Math.Ceiling(maxDistance / _cell) + 1;

                var best = -1;
                var bestDist = maxDistance * maxDistance;

                for (var ring = 0; ring <= maxRings; ring++)
                {
                    var found = SearchRing(target, ring, ref best, ref bestDist);

                    // One more ring after the first hit: a closer point can sit just over the
                    // voxel boundary.
                    if (found && ring > 0)
                        break;
                    if (best >= 0 && ring > 0)
                        break;
                }

                return best;
            }

            private bool SearchRing(Point3d target, int ring, ref int best, ref double bestDist)
            {
                var (cx, cy, cz) = Coords(target);
                var found = false;

                for (var dx = -ring; dx <= ring; dx++)
                for (var dy = -ring; dy <= ring; dy++)
                for (var dz = -ring; dz <= ring; dz++)
                {
                    // Only the shell of the cube; the interior was covered by earlier rings.
                    if (ring > 0 && Math.Abs(dx) != ring && Math.Abs(dy) != ring && Math.Abs(dz) != ring)
                        continue;

                    if (!_cells.TryGetValue(Key(cx + dx, cy + dy, cz + dz), out var bucket))
                        continue;

                    foreach (var i in bucket)
                    {
                        var d = _points[i].DistanceToSquared(target);
                        if (d >= bestDist) continue;
                        bestDist = d;
                        best = i;
                        found = true;
                    }
                }

                return found;
            }

            private int MaxRings(Point3d target)
            {
                var span = Math.Max(_bounds.Diagonal.Length, _cell);
                var away = _bounds.Contains(target) ? 0.0 : target.DistanceTo(_bounds.ClosestPoint(target));
                return (int)Math.Ceiling((span + away) / _cell) + 1;
            }

            private (int x, int y, int z) Coords(Point3d p) => (
                (int)Math.Floor((p.X - _bounds.Min.X) / _cell),
                (int)Math.Floor((p.Y - _bounds.Min.Y) / _cell),
                (int)Math.Floor((p.Z - _bounds.Min.Z) / _cell));

            private long Key(Point3d p)
            {
                var (x, y, z) = Coords(p);
                return Key(x, y, z);
            }

            private static long Key(int x, int y, int z)
                => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (uint)(z & 0x1FFFFF);
        }

        private static FieldResult ReadInternalField(string fieldPath, string field, double time, CaseHandle source)
        {
            var text = File.ReadAllText(fieldPath);
            var isVector = text.IndexOf("volVectorField", StringComparison.Ordinal) >= 0;
            var result = new FieldResult
            {
                FieldName = field,
                Time = time,
                IsVector = isVector,
                Canonical = InferKind(field),
                Source = source,
            };

            if (TryParseNonUniformList(text, isVector, out var points, out var scalars, out var vectors))
            {
                result.Points.AddRange(points);
                result.Scalars.AddRange(scalars);
                result.Vectors.AddRange(vectors);
            }
            else if (TryParseUniform(text, isVector, out var scalar, out var vector))
            {
                result.Points.Add(Point3d.Origin);
                if (isVector)
                    result.Vectors.Add(vector);
                else
                    result.Scalars.Add(scalar);
            }

            if (result.Points.Count > 0)
                result.Bounds = new BoundingBox(result.Points);

            return result;
        }

        private static bool TryParseNonUniformList(
            string text,
            bool isVector,
            out List<Point3d> points,
            out List<double> scalars,
            out List<Vector3d> vectors)
        {
            points = new List<Point3d>();
            scalars = new List<double>();
            vectors = new List<Vector3d>();

            var m = Regex.Match(text, @"internalField\s+nonuniform\s+List<(scalar|vector)>\s+(\d+)\s*\(", RegexOptions.Singleline);
            if (!m.Success)
                return false;

            var start = m.Index + m.Length;
            var end = FindListEnd(text, start);
            if (end < 0) return false;

            var expected = int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                ? n : 0;

            // Hand-rolled scan rather than Regex.Matches. A cell-centre file for a modest
            // urban mesh holds hundreds of thousands of vectors, and materialising a Match
            // object per entry dominated the cost of reading results.
            var numbers = ScanDoubles(text, start, end, expected * (isVector ? 3 : 1));

            if (isVector)
            {
                for (var i = 0; i + 2 < numbers.Count; i += 3)
                    vectors.Add(new Vector3d(numbers[i], numbers[i + 1], numbers[i + 2]));
            }
            else
            {
                scalars.AddRange(numbers);
            }

            return isVector ? vectors.Count > 0 : scalars.Count > 0;
        }

        /// <summary>
        /// Every floating-point token between <paramref name="start"/> and
        /// <paramref name="end"/>. Parentheses and whitespace are separators, so this reads
        /// both scalar lists and vector lists.
        /// </summary>
        private static List<double> ScanDoubles(string text, int start, int end, int capacityHint)
        {
            var values = new List<double>(Math.Max(capacityHint, 16));
            var i = start;

            while (i < end)
            {
                var c = text[i];
                var startsNumber = char.IsDigit(c) || c == '-' || c == '+' || c == '.';
                if (!startsNumber)
                {
                    i++;
                    continue;
                }

                var j = i + 1;
                while (j < end)
                {
                    var d = text[j];
                    if (char.IsDigit(d) || d == '.' || d == 'e' || d == 'E')
                    {
                        j++;
                    }
                    else if ((d == '-' || d == '+') && (text[j - 1] == 'e' || text[j - 1] == 'E'))
                    {
                        j++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (double.TryParse(text.Substring(i, j - i), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                    values.Add(v);

                i = j;
            }

            return values;
        }

        /// <summary>
        /// Index of the parenthesis closing the list that opened just before
        /// <paramref name="start"/>. OpenFOAM puts the terminating <c>;</c> on its own
        /// line, so matching on ");" misses it.
        /// </summary>
        private static int FindListEnd(string text, int start)
        {
            var depth = 1;
            for (var i = start; i < text.Length; i++)
            {
                if (text[i] == '(') depth++;
                else if (text[i] == ')' && --depth == 0) return i;
            }
            return -1;
        }

        private static bool TryParseUniform(string text, bool isVector, out double scalar, out Vector3d vector)
        {
            scalar = 0;
            vector = Vector3d.Zero;

            if (isVector)
            {
                var m = Regex.Match(text, @"internalField\s+uniform\s+\(([-0-9.eE+\s]+)\)");
                if (!m.Success) return false;
                var parts = m.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) return false;
                vector = new Vector3d(
                    double.Parse(parts[0], CultureInfo.InvariantCulture),
                    double.Parse(parts[1], CultureInfo.InvariantCulture),
                    double.Parse(parts[2], CultureInfo.InvariantCulture));
                return true;
            }

            var sm = Regex.Match(text, @"internalField\s+uniform\s+([-0-9.eE+]+)");
            if (!sm.Success) return false;
            scalar = double.Parse(sm.Groups[1].Value, CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>
        /// Parse a raw set file: an optional <c>#</c> header row, then one row per point
        /// holding x, y, z followed by the sampled components.
        /// </summary>
        private static bool TryParseSampleFile(string path, string field, double time, bool isVector, out FieldResult result)
        {
            result = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;

            try
            {
                var fr = new FieldResult { FieldName = field, Time = time, IsVector = isVector, Canonical = InferKind(field) };

                foreach (var line in File.ReadAllLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("#"))
                        continue;

                    var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    var needed = isVector ? 6 : 4;
                    if (parts.Length < needed) continue;

                    var values = new double[needed];
                    var ok = true;
                    for (var i = 0; i < needed && ok; i++)
                        ok = double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]);
                    if (!ok) continue;

                    fr.Points.Add(new Point3d(values[0], values[1], values[2]));
                    if (isVector)
                        fr.Vectors.Add(new Vector3d(values[3], values[4], values[5]));
                    else
                        fr.Scalars.Add(values[3]);
                }

                if (fr.Count == 0) return false;
                fr.Bounds = new BoundingBox(fr.Points);
                result = fr;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Write the <c>sample</c> function object. The file must be named after the
        /// function (<c>system/sample</c>) for <c>-func sample</c> to find it, the set
        /// type is <c>points</c> (<c>cloud</c> was removed in OpenFOAM 12), and
        /// <c>ordered yes</c> keeps the output rows in the order they were supplied.
        /// </summary>
        private static void WriteSampleDict(string caseDir, IReadOnlyList<Point3d> points, string field)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      sample;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("type            sets;");
            sb.AppendLine("libs            (\"libsampling.so\");");
            sb.AppendLine("setFormat       raw;");
            sb.AppendLine("interpolationScheme cellPoint;");
            sb.AppendLine($"fields          ({field});");
            sb.AppendLine("sets");
            sb.AppendLine("(");
            sb.AppendLine("    probes");
            sb.AppendLine("    {");
            sb.AppendLine("        type    points;");
            sb.AppendLine("        ordered yes;");
            sb.AppendLine("        axis    xyz;");
            sb.AppendLine("        points");
            sb.AppendLine("        (");
            foreach (var p in points)
                sb.AppendLine($"            ({p.X.ToString(CultureInfo.InvariantCulture)} {p.Y.ToString(CultureInfo.InvariantCulture)} {p.Z.ToString(CultureInfo.InvariantCulture)})");
            sb.AppendLine("        );");
            sb.AppendLine("    }");
            sb.AppendLine(");");

            var path = Path.Combine(caseDir, "system", "sample");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString());
        }

        private static string ResolveTimeDirectory(string caseDir, double time)
        {
            var formatted = FormatTime(time);
            var candidate = Path.Combine(caseDir, formatted);
            if (Directory.Exists(candidate))
                return candidate;

            // pick nearest existing
            var dirs = Directory.GetDirectories(caseDir)
                .Select(Path.GetFileName)
                .Where(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                .Select(n => double.Parse(n, CultureInfo.InvariantCulture))
                .OrderBy(v => Math.Abs(v - time))
                .ToList();

            if (dirs.Count == 0)
                return Path.Combine(caseDir, "0");

            return Path.Combine(caseDir, FormatTime(dirs[0]));
        }

        private static string FormatTime(double time)
            => time.ToString("0.######", CultureInfo.InvariantCulture);

        private static CanonicalField? InferKind(string field)
            => OpenFoamFieldVocabulary.Instance.TryInterpret(field, out var canonical)
                ? canonical
                : (CanonicalField?)null;
    }
}
