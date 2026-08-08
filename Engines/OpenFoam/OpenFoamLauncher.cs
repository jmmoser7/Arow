using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Engines.Common;
using Rhino.Geometry;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// Runs the OpenFOAM utilities: blockMesh and snappyHexMesh to prepare the case, then
    /// the solver itself. Everything here is a child process, so most of the work is
    /// deciding what to do when one of them succeeds in the wrong way - a mesh missing its
    /// tunnel walls, or a solve that exits without iterating - because both look like
    /// success to the exit code and like a plausible result downstream.
    /// </summary>
    internal sealed class OpenFoamLauncher : IEngineLauncher
    {
        private readonly OpenFoamRunner _runner;

        public OpenFoamLauncher(OpenFoamRunner runner)
        {
            _runner = runner;
        }

        // ---- preparation: mesh the case -----------------------------------------

        public MeshHandle Prepare(
            CaseHandle caseHandle,
            CaseIntent intent,
            DiscretizationPlan plan,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));
            if (intent == null)
                throw new ArgumentNullException(nameof(intent));

            var caseDir = caseHandle.Directory;
            if (string.IsNullOrWhiteSpace(caseDir))
                throw new InvalidOperationException("CaseHandle.Directory is empty.");

            var spec = MeshSpec.FromIntent(intent.Resolution, intent.Geometry)
                       ?? throw new InvalidOperationException("The case intent carries no resolution to mesh from.");

            progress?.Report(0.05, "Exporting geometry STL...");
            var triDir = Path.Combine(caseDir, "constant", "triSurface");
            Directory.CreateDirectory(triDir);
            var stlPath = Path.Combine(triDir, OpenFoamDefaults.GeometryStlName);

            // snappyHexMesh reads ASCII here; surfaceFeatureExtract is happier with it too.
            StlWriter.Write(spec.Geometry, stlPath, binary: false);

            progress?.Report(0.15, "Writing mesh dictionaries...");
            OpenFoamDictionaryWriter.WriteBlockMeshDict(spec, caseDir);
            OpenFoamDictionaryWriter.WriteSnappyHexMeshDict(spec, caseDir);
            OpenFoamDictionaryWriter.WriteSurfaceFeatureExtractDict(caseDir);

            // A new mesh invalidates every previously written time directory: the fields in
            // them have the old cell count. Left in place they also make controlDict's
            // startFrom latestTime resume at the end time, so the solver exits immediately
            // without iterating and the run silently produces no residuals.
            ClearResultTimeDirectories(caseDir);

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

            // checkMesh sees the finished mesh; the combined log starts with blockMesh, whose
            // background count would report a snappyHexMesh failure as a healthy mesh.
            var cellCount = OpenFoamFieldReader.ParseCellCount(check.CombinedLog);
            if (cellCount <= 0)
                cellCount = OpenFoamFieldReader.ParseCellCount(combinedLog);

            var missingPatches = MissingTunnelPatches(caseDir);
            if (missingPatches.Count > 0)
            {
                // Losing the tunnel walls means snappyHexMesh kept the wrong side of the
                // geometry. The solve would still run, on a mesh with no inlet, and report
                // a perfectly still flow as a converged result.
                throw new InvalidOperationException(
                    "snappyHexMesh produced a mesh without the tunnel boundaries " +
                    $"({string.Join(", ", missingPatches)}). The seed point for the fluid region " +
                    "ended up inside a solid, which usually means the geometry is not closed or " +
                    "the domain does not surround it.");
            }

            var isValid = check.ExitCode == 0 && cellCount > 0;
            var report = BuildMeshReport(check.CombinedLog, cellCount, isValid);

            progress?.Report(1.0, isValid ? $"Mesh complete ({cellCount:N0} cells)" : "Mesh finished with warnings");

            if (plan != null)
                plan.CellCount = cellCount;

            var handle = new MeshHandle
            {
                CaseDirectory = caseDir,
                Engine = SolverEngine.OpenFoam,
                CellCount = cellCount,
                IsValid = isValid,
                Domain = spec.Domain,
                Preview = BuildPreviewMesh(spec),
                Strategy = DiscretizationStrategy.BodyFittedUnstructured,
                Plan = plan,
            };
            if (report != null)
                handle.Report.AddRange(report);
            return handle;
        }

        // ---- the solve ----------------------------------------------------------

        public RunTelemetry Run(
            CaseHandle caseHandle,
            CaseIntent intent,
            ISolveMonitor monitor,
            CancellationToken cancellation)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));

            var setup = CaseSetup.FromIntent(intent);
            var solver = setup?.Solver ?? new SolverConfig();
            var run = setup?.Run ?? new RunConfig();

            var token = monitor?.Cancellation ?? cancellation;
            var sink = (IProgressSink)monitor ?? NullProgressSink.Instance;

            var majorVersion = _runner.Runtime.OpenFoamMajorVersion;

            sink.Report(0.02, "Updating controlDict for solve...");
            OpenFoamDictionaryWriter.UpdateControlDictForSolve(caseHandle.Directory, solver, run, majorVersion);

            var app = OpenFoamDictionaryWriter.ResolveRunCommand(solver, majorVersion);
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

            var cores = ResolveCores(run.Cores);
            var parallel = cores > 1 ? PrepareParallel(caseHandle.Directory, app, cores, sink, token) : null;

            sink.Report(0.05, parallel != null ? $"Running {app} on {cores} cores..." : $"Running {app}...");

            var command = parallel ?? app;
            var result = _runner.Run(caseHandle.Directory, command, wrappedSink, token, app);
            WriteSolveLog(caseHandle.Directory, result.CombinedLog);
            result.ThrowIfFailed(app);

            if (parallel != null)
                Reconstruct(caseHandle.Directory, solver, sink, token);

            residuals.Iterations = Math.Max(iteration, residuals.Iterations);

            if (residuals.Series.Count == 0)
            {
                // The solver exited without printing a single residual. Claiming
                // run.MaxIterations here would report a run that never happened, which is
                // how an instantly-exiting solve used to look successful.
                residuals.Verdict = ConvergenceVerdict.Unknown;
                throw new InvalidOperationException(
                    $"{app} exited without solving anything: no residuals were printed.\n" +
                    LogTail(result.CombinedLog, 15));
            }

            residuals.Verdict = OpenFoamFieldReader.EvaluateVerdict(residuals, run.ConvergenceCriterion);
            residuals.Message = DescribeVerdict(residuals, run.ConvergenceCriterion);

            EnsureFlowDeveloped(caseHandle.Directory);

            monitor?.ReportResiduals(residuals);
            monitor?.Report(1.0, residuals.Verdict.ToString());

            caseHandle.Study = solver.Study;
            caseHandle.Solved = true;
            caseHandle.LastRun = DateTime.UtcNow;
            OpenFoamFieldReader.PopulateCaseTimes(caseHandle);

            return RunTelemetry.FromResiduals(residuals);
        }

        private static string DescribeVerdict(Residuals residuals, double criterion)
        {
            var worst = residuals.WorstLatest() ?? double.NaN;
            var w = worst.ToString("0.###e+0");
            var crit = criterion.ToString("0.###e+0");
            var iters = residuals.Iterations;

            switch (residuals.Verdict)
            {
                case ConvergenceVerdict.Converged:
                    return $"Converged after {iters} iterations: worst residual {w} is within {crit}.";
                case ConvergenceVerdict.Converging:
                    return $"Still converging after {iters} iterations: worst residual {w}, criterion {crit}. " +
                           "Raise the iteration limit to take it further.";
                case ConvergenceVerdict.Stalled:
                    return $"Stalled at worst residual {w} after {iters} iterations, short of {crit}. " +
                           "Usually mesh quality or an over-tight relaxation factor.";
                case ConvergenceVerdict.Diverged:
                    return $"Diverged: residuals grew to {w} by iteration {iters}. " +
                           "Check inflow speed, mesh quality and the discretisation schemes.";
                default:
                    return "Convergence could not be determined from the solver log.";
            }
        }

        // ---- running the utilities ----------------------------------------------

        /// <summary>
        /// Keep the solver output next to the case. Without it a run that misbehaves
        /// leaves nothing behind to read once the Grasshopper session is gone.
        /// </summary>
        private static void WriteSolveLog(string caseDir, string log)
        {
            if (string.IsNullOrWhiteSpace(caseDir) || !Directory.Exists(caseDir))
                return;

            try { File.WriteAllText(Path.Combine(caseDir, "log.solve"), log ?? string.Empty); }
            catch { /* the log is a convenience, never a reason to fail the solve */ }
        }

        /// <summary>The last <paramref name="lines"/> non-blank lines of an engine log.</summary>
        internal static string LogTail(string log, int lines)
        {
            if (string.IsNullOrWhiteSpace(log))
                return "The engine produced no output.";

            var all = log.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var start = Math.Max(0, all.Length - lines);
            return string.Join("\n", all, start, all.Length - start);
        }

        /// <summary>Cores to actually use: at least one, never more than the machine has.</summary>
        private static int ResolveCores(int requested)
            => Math.Max(1, Math.Min(requested, Environment.ProcessorCount));

        /// <summary>
        /// Decompose the case and return the launcher command, or null to stay serial. A
        /// missing MPI runtime or a failed decomposition is reported and falls back rather
        /// than aborting the solve: the serial answer is the same answer, just slower.
        /// </summary>
        private string PrepareParallel(string caseDir, string app, int cores, IProgressSink sink, CancellationToken token)
        {
            var command = _runner.TryBuildParallelCommand(app, cores);
            if (command == null)
            {
                sink.Log($"No MPI launcher found; running {app} on a single core.");
                return null;
            }

            OpenFoamDictionaryWriter.WriteDecomposeParDict(caseDir, cores);

            sink.Report(0.04, $"Decomposing into {cores} subdomains...");
            var decomposed = _runner.Run(caseDir, "decomposePar -force", NullProgressSink.Instance, token, "decomposePar");
            if (decomposed.ExitCode != 0)
            {
                sink.Log("decomposePar failed; running on a single core instead.");
                sink.Log(LogTail(decomposed.CombinedLog, 10));
                return null;
            }

            return command;
        }

        /// <summary>
        /// Merge the per-processor results back into time directories the readers understand.
        /// Steady runs only need the last time; a transient study needs all of them.
        /// </summary>
        private void Reconstruct(string caseDir, SolverConfig solver, IProgressSink sink, CancellationToken token)
        {
            sink.Report(0.97, "Reconstructing results...");

            var args = solver?.Study == StudyType.TransientWind ? "reconstructPar" : "reconstructPar -latestTime";
            var result = _runner.Run(caseDir, args, NullProgressSink.Instance, token, "reconstructPar");
            result.ThrowIfFailed("reconstructPar");

            foreach (var dir in Directory.GetDirectories(caseDir, "processor*"))
            {
                try { Directory.Delete(dir, true); }
                catch { /* leftovers are harmless once the results are reconstructed */ }
            }
        }

        // ---- catching successful-looking failures -------------------------------

        /// <summary>
        /// Fail when the solved velocity field is still essentially at rest while the inlet
        /// prescribes a real wind speed. A converged-looking log plus a motionless domain is
        /// what a mis-mapped inlet patch looks like, and the downstream components cannot
        /// tell that apart from genuinely calm air.
        /// </summary>
        private static void EnsureFlowDeveloped(string caseDir)
        {
            var inletSpeed = MaxBoundaryVectorMagnitude(Path.Combine(caseDir, "0", "U"));
            if (inletSpeed <= 1e-6)
                return;

            var latest = LatestTimeFieldPath(caseDir, "U");
            if (latest == null)
                return;

            var interior = MaxInternalVectorMagnitude(latest);
            if (interior < 0 || interior >= inletSpeed * 0.05)
                return;

            throw new InvalidOperationException(
                $"The solve finished but the air never moved: the fastest cell reached " +
                $"{interior:0.###} m/s against an inlet of {inletSpeed:0.###} m/s. " +
                "The inlet boundary is not feeding the domain — check that the domain " +
                "encloses the geometry and that the wind direction matches the domain frame.");
        }

        private static string LatestTimeFieldPath(string caseDir, string field)
        {
            var best = 0.0;
            string bestPath = null;
            foreach (var dir in Directory.GetDirectories(caseDir))
            {
                var name = Path.GetFileName(dir);
                if (!double.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) || t <= 0)
                    continue;

                var path = Path.Combine(dir, field);
                if (t >= best && File.Exists(path))
                {
                    best = t;
                    bestPath = path;
                }
            }
            return bestPath;
        }

        /// <summary>Largest magnitude among the <c>uniform (x y z)</c> entries in a field's boundaryField.</summary>
        private static double MaxBoundaryVectorMagnitude(string path)
        {
            if (!File.Exists(path)) return 0;

            var max = 0.0;
            try
            {
                foreach (Match m in Regex.Matches(
                             File.ReadAllText(path),
                             @"uniform\s*\(\s*(\S+)\s+(\S+)\s+(\S+)\s*\)"))
                {
                    if (TryVectorLength(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, out var len))
                        max = Math.Max(max, len);
                }
            }
            catch { return 0; }

            return max;
        }

        /// <summary>Largest magnitude in a field's internalField list, or -1 when it cannot be read.</summary>
        private static double MaxInternalVectorMagnitude(string path)
        {
            try
            {
                var max = -1.0;
                var inList = false;
                foreach (var raw in File.ReadLines(path))
                {
                    var line = raw.Trim();
                    if (!inList)
                    {
                        if (line.StartsWith("internalField", StringComparison.Ordinal))
                            inList = true;
                        continue;
                    }

                    if (line.StartsWith("boundaryField", StringComparison.Ordinal))
                        break;
                    if (line.Length < 7 || line[0] != '(' || line[line.Length - 1] != ')')
                        continue;

                    var parts = line.Substring(1, line.Length - 2)
                        .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 3) continue;

                    if (TryVectorLength(parts[0], parts[1], parts[2], out var len))
                        max = Math.Max(max, len);
                }
                return max;
            }
            catch { return -1; }
        }

        private static bool TryVectorLength(string a, string b, string c, out double length)
        {
            length = 0;
            var inv = CultureInfo.InvariantCulture;
            var style = NumberStyles.Float;
            if (!double.TryParse(a, style, inv, out var x) ||
                !double.TryParse(b, style, inv, out var y) ||
                !double.TryParse(c, style, inv, out var z))
                return false;

            length = Math.Sqrt(x * x + y * y + z * z);
            return true;
        }

        /// <summary>
        /// Which of the six blockMesh tunnel faces are absent from the finished mesh.
        /// Returns nothing when the boundary file cannot be read, so a parsing quirk never
        /// blocks an otherwise good mesh.
        /// </summary>
        private static List<string> MissingTunnelPatches(string caseDir)
        {
            var missing = new List<string>();
            var boundaryPath = Path.Combine(caseDir, "constant", "polyMesh", "boundary");
            if (!File.Exists(boundaryPath))
                return missing;

            string text;
            try { text = File.ReadAllText(boundaryPath); }
            catch { return missing; }

            foreach (var name in new[] { "xMin", "xMax", "yMin", "yMax", "zMin", "zMax" })
            {
                if (!Regex.IsMatch(text, @"^\s*" + name + @"\s*$", RegexOptions.Multiline))
                    missing.Add(name);
            }

            return missing;
        }

        /// <summary>
        /// Delete every written time directory except the initial-condition one ("0"),
        /// plus function-object output, so the case is ready for a fresh solve.
        /// </summary>
        private static void ClearResultTimeDirectories(string caseDir)
        {
            if (string.IsNullOrWhiteSpace(caseDir) || !Directory.Exists(caseDir))
                return;

            // Decomposed copies of a previous run hold the old cell count too, and
            // decomposePar -force would otherwise reuse them.
            foreach (var dir in Directory.GetDirectories(caseDir, "processor*"))
            {
                try { Directory.Delete(dir, true); }
                catch { /* reported below if it also blocks a time directory */ }
            }

            var locked = new List<string>();
            foreach (var dir in Directory.GetDirectories(caseDir))
            {
                var name = Path.GetFileName(dir);
                var isTimeDir = double.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out var t);

                if (!isTimeDir || t == 0.0)
                    continue;

                try { Directory.Delete(dir, true); }
                catch { locked.Add(name); }
            }

            // Leaving one behind is not cosmetic: the results components would read it as
            // the latest time and report values computed on the previous mesh.
            if (locked.Count > 0)
            {
                throw new IOException(
                    $"Could not remove results from a previous run ({string.Join(", ", locked)}) in {caseDir}. " +
                    "Close anything holding those files (ParaView, a text editor) and re-run.");
            }

            var postProcessing = Path.Combine(caseDir, "postProcessing");
            if (Directory.Exists(postProcessing))
            {
                try { Directory.Delete(postProcessing, true); }
                catch { /* best effort */ }
            }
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
            var meshes = Mesh.CreateFromBrep(domain.Boundary, mp);
            if (meshes == null || meshes.Length == 0)
                return null;

            var combined = new Mesh();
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
