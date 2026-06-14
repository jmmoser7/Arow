using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Engines;
using Rhino.Geometry;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>OpenFOAM RANS provider (simpleFoam validated track).</summary>
    public sealed class OpenFoamProvider : ISolverProvider
    {
        private readonly OpenFoamRunner _runner = new OpenFoamRunner();

        public SolverEngine Engine => SolverEngine.OpenFoam;

        public string DisplayName => "OpenFOAM";

        public SolverCapabilities Capabilities { get; } = new SolverCapabilities
        {
            SupportsBuoyancy = true,
            SupportsTransient = true,
            SupportsGpu = false,
            SupportsMultiDirection = true,
            RequiresWatertightGeometry = true,
            SupportedStudies = new[]
            {
                StudyType.SteadyWind,
                StudyType.TransientWind,
                StudyType.Buoyancy,
                StudyType.NaturalVentilation,
            },
        };

        public bool IsAvailable(out string detail)
            => OpenFoamRunner.TryDetect(out _, out detail);

        public CaseHandle WriteCase(CaseSetup setup, IProgressSink progress)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var solver = setup.Solver ?? new SolverConfig();
            var projectDir = ResolveProjectDirectory(setup.ProjectDirectory);
            var caseName = string.IsNullOrWhiteSpace(setup.Name) ? "case" : setup.Name;
            var caseDir = Path.Combine(projectDir, caseName);

            progress?.Report(0.05, "Writing OpenFOAM case dictionaries...");
            OpenFoamDictionaryWriter.WriteCase(setup, caseDir, progress);

            return new CaseHandle
            {
                Directory = caseDir,
                Name = caseName,
                Engine = SolverEngine.OpenFoam,
                Study = solver.Study,
                Solved = false,
            };
        }

        public MeshHandle Mesh(
            CaseHandle caseHandle,
            MeshSpec spec,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));
            if (spec == null)
                throw new ArgumentNullException(nameof(spec));

            EnsureAvailable();
            var caseDir = caseHandle.Directory;
            if (string.IsNullOrWhiteSpace(caseDir))
                throw new InvalidOperationException("CaseHandle.Directory is empty.");

            progress?.Report(0.05, "Exporting geometry STL...");
            var triDir = Path.Combine(caseDir, "constant", "triSurface");
            Directory.CreateDirectory(triDir);
            var stlPath = Path.Combine(triDir, OpenFoamDefaults.GeometryStlName);
            OpenFoamMeshExporter.ExportGeometryStl(spec, stlPath);

            progress?.Report(0.15, "Writing mesh dictionaries...");
            OpenFoamDictionaryWriter.WriteBlockMeshDict(spec, caseDir);
            OpenFoamDictionaryWriter.WriteSnappyHexMeshDict(spec, caseDir);
            OpenFoamDictionaryWriter.WriteSurfaceFeatureExtractDict(caseDir);

            var log = new List<string>();

            progress?.Report(0.25, "Running blockMesh...");
            var block = _runner.Run(caseDir, "blockMesh", progress, cancellation, "blockMesh");
            log.Add(block.CombinedLog);
            block.ThrowIfFailed("blockMesh");

            progress?.Report(0.45, "Extracting surface features...");
            var features = _runner.Run(
                caseDir,
                $"surfaceFeatureExtract {OpenFoamDefaults.GeometryStlName} {OpenFoamDefaults.GeometrySurfaceName}",
                progress,
                cancellation,
                "surfaceFeatureExtract");
            log.Add(features.CombinedLog);
            // Optional step — snappy can run without eMesh for simple geometry.

            progress?.Report(0.65, "Running snappyHexMesh...");
            var snappy = _runner.Run(caseDir, "snappyHexMesh -overwrite", progress, cancellation, "snappyHexMesh");
            log.Add(snappy.CombinedLog);
            snappy.ThrowIfFailed("snappyHexMesh");

            progress?.Report(0.85, "Running checkMesh...");
            var check = _runner.Run(caseDir, "checkMesh", progress, cancellation, "checkMesh");
            log.Add(check.CombinedLog);

            var combinedLog = string.Join("\n", log);
            var cellCount = OpenFoamFieldReader.ParseCellCount(combinedLog);
            if (cellCount <= 0)
                cellCount = OpenFoamFieldReader.ParseCellCount(check.CombinedLog);

            var isValid = check.ExitCode == 0 && cellCount > 0;
            var report = BuildMeshReport(check.CombinedLog, cellCount, isValid);

            progress?.Report(1.0, isValid ? $"Mesh complete ({cellCount:N0} cells)" : "Mesh finished with warnings");

            var handle = new MeshHandle
            {
                CaseDirectory = caseDir,
                Engine = SolverEngine.OpenFoam,
                CellCount = cellCount,
                IsValid = isValid,
                Preview = BuildPreviewMesh(spec),
            };
            if (report != null)
                handle.Report.AddRange(report);
            return handle;
        }

        public void Solve(
            CaseHandle caseHandle,
            SolverConfig solver,
            RunConfig run,
            ISolveMonitor monitor,
            CancellationToken cancellation)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));

            EnsureAvailable();
            solver = solver ?? new SolverConfig();
            run = run ?? new RunConfig();

            var token = monitor?.Cancellation ?? cancellation;
            var sink = (IProgressSink)monitor ?? NullProgressSink.Instance;

            sink.Report(0.02, "Updating controlDict for solve...");
            OpenFoamDictionaryWriter.UpdateControlDictForSolve(caseHandle.Directory, solver, run);

            var app = OpenFoamDictionaryWriter.ResolveApplication(solver);
            var residuals = new Residuals();
            var iteration = 0;
            var lastReport = DateTime.UtcNow;

            void OnLog(string line)
            {
                sink.Log(line);
                OpenFoamFieldReader.ParseResidualLine(line, residuals);

                if ((DateTime.UtcNow - lastReport).TotalMilliseconds < 250)
                    return;

                lastReport = DateTime.UtcNow;
                iteration = Math.Max(iteration, residuals.Iterations);
                var fraction = run.MaxIterations > 0
                    ? Math.Min(0.99, iteration / (double)run.MaxIterations)
                    : 0.5;

                monitor?.ReportResiduals(CloneResiduals(residuals));
                monitor?.Report(fraction, $"Solving ({app})");
            }

            var wrappedSink = new LoggingProgressSink(sink, OnLog);
            sink.Report(0.05, $"Running {app}...");

            var result = _runner.Run(caseHandle.Directory, app, wrappedSink, token, app);
            result.ThrowIfFailed(app);

            iteration = Math.Max(iteration, residuals.Iterations);
            if (iteration == 0)
                iteration = run.MaxIterations;

            residuals.Iterations = iteration;
            residuals.Verdict = OpenFoamFieldReader.EvaluateVerdict(residuals, run.ConvergenceCriterion);
            residuals.Message = residuals.Verdict switch
            {
                ConvergenceVerdict.Converged => "Residuals met the convergence criterion.",
                ConvergenceVerdict.Converging => "Solution is still converging.",
                ConvergenceVerdict.Stalled => "Residuals stopped improving before reaching the criterion.",
                ConvergenceVerdict.Diverged => "Solution diverged (check boundary conditions and schemes).",
                _ => "Convergence could not be determined from the solver log.",
            };

            monitor?.ReportResiduals(residuals);
            monitor?.Report(1.0, residuals.Verdict.ToString());

            caseHandle.Study = solver.Study;
            caseHandle.Solved = true;
            caseHandle.LastRun = DateTime.UtcNow;
            OpenFoamFieldReader.PopulateCaseTimes(caseHandle);
        }

        public FieldResult ReadField(
            CaseHandle caseHandle,
            string field,
            double? time,
            IReadOnlyList<Point3d> samplePoints)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));
            if (string.IsNullOrWhiteSpace(field))
                throw new ArgumentException("Field name is required.", nameof(field));

            EnsureAvailable();

            var result = OpenFoamFieldReader.ReadFieldFromCase(
                caseHandle,
                field,
                time,
                samplePoints,
                _runner,
                CancellationToken.None);

            result.Source = caseHandle;
            return result;
        }

        private void EnsureAvailable()
        {
            if (!IsAvailable(out var detail))
                throw new InvalidOperationException(detail);
        }

        private static string ResolveProjectDirectory(string projectDirectory)
        {
            if (!string.IsNullOrWhiteSpace(projectDirectory))
                return projectDirectory;

            return Path.Combine(Path.GetTempPath(), OpenFoamDefaults.DefaultProjectRoot);
        }

        private static IEnumerable<string> BuildMeshReport(string checkLog, long cellCount, bool isValid)
        {
            yield return $"Cells: {cellCount:N0}";
            yield return isValid ? "checkMesh: passed" : "checkMesh: review log for warnings";

            if (string.IsNullOrWhiteSpace(checkLog))
                yield break;

            foreach (var line in checkLog.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.IndexOf("Mesh ok", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("Failed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("cells:", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    yield return line.Trim();
                }
            }
        }

        private static Mesh BuildPreviewMesh(MeshSpec spec)
        {
            var domain = spec?.Domain;
            if (domain?.Boundary == null || !domain.Boundary.IsValid)
                return null;

            var mp = MeshingParameters.Default;
            var meshes = Rhino.Geometry.Mesh.CreateFromBrep(domain.Boundary, mp);
            if (meshes == null || meshes.Length == 0)
                return null;

            var combined = new Rhino.Geometry.Mesh();
            foreach (var m in meshes)
                combined.Append(m);
            return combined.IsValid ? combined : null;
        }

        private static Residuals CloneResiduals(Residuals source)
        {
            var copy = new Residuals
            {
                Iterations = source.Iterations,
                Verdict = source.Verdict,
                Message = source.Message,
            };
            foreach (var kv in source.Series)
                copy.Series[kv.Key] = new List<double>(kv.Value);
            return copy;
        }

        private sealed class LoggingProgressSink : IProgressSink
        {
            private readonly IProgressSink _inner;
            private readonly Action<string> _onLog;

            public LoggingProgressSink(IProgressSink inner, Action<string> onLog)
            {
                _inner = inner;
                _onLog = onLog;
            }

            public void Report(double fraction, string status) => _inner?.Report(fraction, status);

            public void Log(string line)
            {
                _inner?.Log(line);
                _onLog?.Invoke(line);
            }
        }
    }
}
