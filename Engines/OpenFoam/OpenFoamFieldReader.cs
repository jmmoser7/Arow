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
    internal static class OpenFoamMeshExporter
    {
        public static void ExportGeometryStl(MeshSpec spec, string stlPath)
        {
            var combined = new Mesh();
            foreach (var geo in spec.Geometry ?? Enumerable.Empty<GeometryBase>())
            {
                if (geo == null) continue;
                var meshes = MeshFromGeometry(geo);
                foreach (var m in meshes)
                {
                    if (m == null || !m.IsValid) continue;
                    combined.Append(m);
                }
            }

            if (!combined.IsValid || combined.Faces.Count == 0)
                throw new InvalidOperationException("MeshSpec.Geometry did not yield a valid triangulated surface for STL export.");

            combined.Normals.ComputeNormals();
            combined.FaceNormals.ComputeFaceNormals();
            combined.UnifyNormals();

            WriteAsciiStl(stlPath, combined);
        }

        private static IEnumerable<Mesh> MeshFromGeometry(GeometryBase geo)
        {
            if (geo is Mesh mesh)
            {
                yield return mesh.DuplicateMesh();
                yield break;
            }

            if (geo is Brep brep)
            {
                var mp = MeshingParameters.Default;
                mp.SimplePlanes = true;
                var meshes = Mesh.CreateFromBrep(brep, mp);
                if (meshes != null)
                {
                    foreach (var m in meshes)
                        yield return m;
                }
                yield break;
            }

            if (geo is Extrusion ext && ext.ToBrep() is Brep extBrep)
            {
                foreach (var m in MeshFromGeometry(extBrep))
                    yield return m;
            }
        }

        private static void WriteAsciiStl(string path, Mesh mesh)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            var sb = new StringBuilder();
            sb.AppendLine("solid geometry");
            for (var i = 0; i < mesh.Faces.Count; i++)
            {
                var face = mesh.Faces[i];
                Point3d a, b, c;
                if (face.IsTriangle)
                {
                    a = mesh.Vertices[face.A];
                    b = mesh.Vertices[face.B];
                    c = mesh.Vertices[face.C];
                }
                else
                {
                    mesh.Faces.ConvertQuadsToTriangles();
                    face = mesh.Faces[i];
                    a = mesh.Vertices[face.A];
                    b = mesh.Vertices[face.B];
                    c = mesh.Vertices[face.C];
                }

                var n = Vector3d.CrossProduct(b - a, c - a);
                n.Unitize();
                sb.AppendLine($"  facet normal {Fmt(n.X)} {Fmt(n.Y)} {Fmt(n.Z)}");
                sb.AppendLine("    outer loop");
                sb.AppendLine($"      vertex {Fmt(a.X)} {Fmt(a.Y)} {Fmt(a.Z)}");
                sb.AppendLine($"      vertex {Fmt(b.X)} {Fmt(b.Y)} {Fmt(b.Z)}");
                sb.AppendLine($"      vertex {Fmt(c.X)} {Fmt(c.Y)} {Fmt(c.Z)}");
                sb.AppendLine("    endloop");
                sb.AppendLine("  endfacet");
            }
            sb.AppendLine("endsolid geometry");
            File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        }

        private static string Fmt(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    }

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

            if (worst.Value <= criterion)
                return ConvergenceVerdict.Converged;

            if (double.IsNaN(worst.Value) || double.IsInfinity(worst.Value) || worst.Value > criterion * 1e3)
                return ConvergenceVerdict.Diverged;

            var stalled = true;
            foreach (var series in residuals.Series.Values)
            {
                if (series.Count < 5) { stalled = false; break; }
                var tail = series.Skip(series.Count - 5).ToList();
                var range = tail.Max() - tail.Min();
                if (range > criterion * 0.1) { stalled = false; break; }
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

            return ReadInternalField(fieldPath, field, t, handle);
        }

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
            WriteSampleDict(caseDir, samplePoints);
            var result = runner.Run(caseDir, "postProcess -func sample -latestTime", NullProgressSink.Instance, cancellation, "postProcess sample");
            result.ThrowIfFailed("postProcess sample");

            var sampleDir = Path.Combine(timeDir, "sample");
            var rawPath = Directory.Exists(sampleDir)
                ? Directory.GetFiles(sampleDir, field, SearchOption.AllDirectories).FirstOrDefault()
                : null;

            if (rawPath != null && TryParseSampleFile(rawPath, field, time, out var sampled))
                return sampled;

            // Fallback: nearest cell centre from internal field
            var fieldPath = Path.Combine(timeDir, field);
            var internalResult = ReadInternalField(fieldPath, field, time, null);
            return NearestSample(internalResult, samplePoints, field, time);
        }

        private static FieldResult NearestSample(FieldResult source, IReadOnlyList<Point3d> points, string field, double time)
        {
            var result = new FieldResult
            {
                FieldName = field,
                Time = time,
                IsVector = source.IsVector,
                Kind = InferKind(field),
            };

            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                result.Points.Add(p);
                var idx = NearestIndex(source.Points, p);
                if (source.IsVector && idx < source.Vectors.Count)
                    result.Vectors.Add(source.Vectors[idx]);
                else if (!source.IsVector && idx < source.Scalars.Count)
                    result.Scalars.Add(source.Scalars[idx]);
            }

            return result;
        }

        private static int NearestIndex(IReadOnlyList<Point3d> points, Point3d target)
        {
            var best = 0;
            var bestDist = double.MaxValue;
            for (var i = 0; i < points.Count; i++)
            {
                var d = points[i].DistanceToSquared(target);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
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
                Kind = InferKind(field),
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

            var count = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var start = m.Index + m.Length;
            var end = text.IndexOf(");", start, StringComparison.Ordinal);
            if (end < 0) return false;

            var body = text.Substring(start, end - start);
            if (isVector)
            {
                var vm = Regex.Matches(body, @"\(([-0-9.eE+\s]+)\)");
                foreach (Match match in vm)
                {
                    var parts = match.Groups[1].Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3 &&
                        double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                        double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                        double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                    {
                        vectors.Add(new Vector3d(x, y, z));
                        points.Add(Point3d.Origin);
                    }
                }
            }
            else
            {
                var sm = Regex.Matches(body, @"([-0-9.eE+]+)");
                foreach (Match match in sm)
                {
                    if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                    {
                        scalars.Add(val);
                        points.Add(Point3d.Origin);
                    }
                }
            }

            return isVector ? vectors.Count > 0 : scalars.Count > 0;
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

        private static bool TryParseSampleFile(string path, string field, double time, out FieldResult result)
        {
            result = null;
            try
            {
                var lines = File.ReadAllLines(path);
                var isVector = field.Equals("U", StringComparison.OrdinalIgnoreCase);
                var fr = new FieldResult { FieldName = field, Time = time, IsVector = isVector, Kind = InferKind(field) };

                foreach (var line in lines.Skip(1))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 4) continue;

                    if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                        double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                        double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                    {
                        fr.Points.Add(new Point3d(x, y, z));
                        if (isVector && parts.Length >= 6)
                        {
                            fr.Vectors.Add(new Vector3d(
                                double.Parse(parts[3], CultureInfo.InvariantCulture),
                                double.Parse(parts[4], CultureInfo.InvariantCulture),
                                double.Parse(parts[5], CultureInfo.InvariantCulture)));
                        }
                        else if (parts.Length >= 4)
                        {
                            fr.Scalars.Add(double.Parse(parts[3], CultureInfo.InvariantCulture));
                        }
                    }
                }

                if (fr.Count == 0) return false;
                result = fr;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void WriteSampleDict(string caseDir, IReadOnlyList<Point3d> points)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      sampleDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("type            sets;");
            sb.AppendLine("libs            (\"libsampling.so\");");
            sb.AppendLine("writeControl    writeTime;");
            sb.AppendLine("setFormat       raw;");
            sb.AppendLine("interpolationScheme cellPoint;");
            sb.AppendLine("fields          (U p k omega T);");
            sb.AppendLine("sets");
            sb.AppendLine("(");
            sb.AppendLine("    probes");
            sb.AppendLine("    {");
            sb.AppendLine("        type    cloud;");
            sb.AppendLine("        axis    xyz;");
            sb.AppendLine("        points");
            sb.AppendLine("        (");
            foreach (var p in points)
                sb.AppendLine($"            ({p.X.ToString(CultureInfo.InvariantCulture)} {p.Y.ToString(CultureInfo.InvariantCulture)} {p.Z.ToString(CultureInfo.InvariantCulture)})");
            sb.AppendLine("        );");
            sb.AppendLine("    }");
            sb.AppendLine(");");

            var path = Path.Combine(caseDir, "system", "sampleDict");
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

        private static FieldKind? InferKind(string field)
        {
            switch (field?.ToUpperInvariant())
            {
                case "U": return FieldKind.Velocity;
                case "P": return FieldKind.Pressure;
                case "K": return FieldKind.TurbulentKineticEnergy;
                case "EPSILON": return FieldKind.DissipationRate;
                case "OMEGA": return FieldKind.SpecificDissipation;
                case "T": return FieldKind.Temperature;
                case "NUT": return FieldKind.TurbulentViscosity;
                default: return null;
            }
        }
    }
}
