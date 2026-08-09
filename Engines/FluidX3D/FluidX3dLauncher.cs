using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Engines.Common;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Builds the generated case and then runs it.
    ///
    /// "Prepare" means compile here rather than mesh: the lattice was fixed the moment the
    /// cell size was chosen, so there is no meshing step to succeed or fail, and the thing
    /// that stands between a written case and a running one is a C++ compiler. The mesh
    /// handle it returns therefore describes a committed discretization rather than a mesh
    /// on disk, which is what that type has come to mean for both engines.
    /// </summary>
    internal sealed class FluidX3dLauncher : IEngineLauncher
    {
        /// <summary>Matches the bulk-speed line the generated setup prints each snapshot.</summary>
        private static readonly Regex MonitorPattern = new Regex(
            @"AEROGH_MONITOR\s+t=(\d+)\s+meanU=([0-9eE+\-.]+)", RegexOptions.Compiled);

        private readonly FluidX3dToolchain _toolchain;

        public FluidX3dLauncher(FluidX3dToolchain toolchain)
        {
            _toolchain = toolchain;
        }

        // ---- preparation: compile the case --------------------------------------

        public MeshHandle Prepare(
            CaseHandle caseHandle,
            CaseIntent intent,
            DiscretizationPlan plan,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            if (caseHandle == null) throw new ArgumentNullException(nameof(caseHandle));

            var metadata = RequireMetadata(caseHandle.Directory);
            var runtime = RequireRuntime();

            FluidX3dBuilder.Build(runtime, caseHandle.Directory, metadata.Fingerprint, progress, cancellation);

            progress?.Report(1.0, $"Lattice ready ({metadata.Lattice.CellCount:N0} cells)");

            var handle = new MeshHandle
            {
                CaseDirectory = caseHandle.Directory,
                Engine = SolverEngine.FluidX3D,
                CellCount = metadata.Lattice.CellCount,
                IsValid = true,
                Strategy = DiscretizationStrategy.UniformLattice,
                Plan = plan,
                Domain = intent?.Domain,
            };

            handle.Report.Add(
                $"Lattice: {metadata.Lattice.Nx} x {metadata.Lattice.Ny} x {metadata.Lattice.Nz} " +
                $"at {metadata.Lattice.Dx:0.###} m");
            handle.Report.Add(
                $"Device memory: {metadata.Lattice.EstimatedMemoryBytes / (1024.0 * 1024.0 * 1024.0):0.##} GB");
            handle.Report.Add(
                $"Run: {metadata.StepCount:N0} steps for {metadata.PhysicalDuration:0.#} s of physical time");

            return handle;
        }

        // ---- the run --------------------------------------------------------------

        public RunTelemetry Run(
            CaseHandle caseHandle,
            CaseIntent intent,
            ISolveMonitor monitor,
            CancellationToken cancellation)
        {
            if (caseHandle == null) throw new ArgumentNullException(nameof(caseHandle));

            var token = monitor?.Cancellation ?? cancellation;
            var sink = (IProgressSink)monitor ?? NullProgressSink.Instance;

            var metadata = RequireMetadata(caseHandle.Directory);
            var runtime = RequireRuntime();

            // A rebuild is cheap when nothing changed and mandatory when it did, so it is
            // checked here too: Solve is reachable without Mesh having run in this session.
            var binary = FluidX3dBuilder.Build(runtime, caseHandle.Directory, metadata.Fingerprint, sink, token);

            // Frames from a previous run would otherwise join this one's averaging window.
            FluidX3dVtkReader.ClearExports(caseHandle.Directory);

            var telemetry = new RunTelemetry
            {
                Kind = TelemetryKind.Stationarity,
                MetricLabel = "bulk speed drift",
            };

            var monitorSeries = new List<double>();
            var lastStep = 0L;

            void OnLog(string line)
            {
                var match = MonitorPattern.Match(line ?? string.Empty);
                if (!match.Success) return;

                lastStep = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                if (!double.TryParse(
                        match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var meanSpeed))
                    return;

                monitorSeries.Add(meanSpeed);
                telemetry.Append("bulk speed", meanSpeed);
                telemetry.Append("drift", Drift(monitorSeries));
                telemetry.Steps = (int)Math.Min(lastStep, int.MaxValue);

                var fraction = metadata.StepCount > 0
                    ? Math.Min(0.99, lastStep / (double)metadata.StepCount)
                    : 0.5;

                monitor?.ReportResiduals(telemetry.AsResiduals());
                monitor?.Report(fraction, $"Simulating ({metadata.TimeAt(lastStep):0.#} of {metadata.PhysicalDuration:0.#} s)");
            }

            sink.Report(0.4, $"Running FluidX3D ({metadata.StepCount:N0} time steps)...");

            var result = Execute(runtime, caseHandle.Directory, binary, intent, new LoggingProgressSink(sink, OnLog), token);
            WriteRunLog(caseHandle.Directory, result.CombinedLog);

            if (result.Cancelled || token.IsCancellationRequested)
                throw new OperationCanceledException(token);

            if (result.ExitCode != 0)
                throw new InvalidOperationException("FluidX3D exited with an error.\n\n" + result.Tail(30));

            if (monitorSeries.Count == 0)
            {
                // The binary ran and said nothing about the flow. Reporting the requested
                // step count here would describe a run that never took a step.
                throw new InvalidOperationException(
                    "FluidX3D produced no monitor output, so nothing was simulated. This is usually OpenCL " +
                    "finding no device to run on.\n\n" + result.Tail(20));
            }

            Conclude(telemetry, monitorSeries, metadata, lastStep);

            caseHandle.Study = intent?.Study?.Type ?? StudyType.SteadyWind;
            caseHandle.Solved = true;
            caseHandle.LastRun = DateTime.UtcNow;
            PopulateCaseTimes(caseHandle, metadata);

            monitor?.ReportResiduals(telemetry.AsResiduals());
            monitor?.Report(1.0, telemetry.Verdict.ToString());

            return telemetry;
        }

        private ProcessResult Execute(
            FluidX3dRuntimeInfo runtime,
            string caseDirectory,
            string binaryPath,
            CaseIntent intent,
            IProgressSink sink,
            CancellationToken cancellation)
        {
            var device = FluidX3dOptions.From(intent).DeviceIndex;
            var deviceArgument = device >= 0 ? device.ToString(CultureInfo.InvariantCulture) : string.Empty;

            // Launched from the case directory so the binary's own location - which is how
            // it resolves both the geometry and the export folder - is this case and not
            // the shared source tree.
            if (runtime.Host == FluidX3dHostKind.NativeWindows)
            {
                return ProcessRunner.Run(
                    binaryPath, deviceArgument, caseDirectory, sink, cancellation, Timeout.Infinite);
            }

            var shellCaseDir = FluidX3dToolchain.ToShellPath(runtime.Host, caseDirectory);
            var script =
                "cd " + OpenFoamPathTranslator.BashQuote(shellCaseDir) + " && " +
                "./" + FluidX3dBuilder.BinaryNameFor(runtime.Host) +
                (device >= 0 ? " " + deviceArgument : string.Empty);

            return FluidX3dToolchain.RunShell(runtime.Host, script, cancellation, Timeout.Infinite, sink);
        }

        // ---- stationarity ---------------------------------------------------------

        /// <summary>
        /// How much the monitored quantity moved between the last reading and the one
        /// before, relative to its size. A run that has settled produces a small number
        /// here; one still filling the domain produces a large one.
        /// </summary>
        private static double Drift(List<double> series)
        {
            if (series.Count < 2) return 1.0;

            var current = series[series.Count - 1];
            var previous = series[series.Count - 2];
            var scale = Math.Max(Math.Abs(current), 1e-9);

            return Math.Abs(current - previous) / scale;
        }

        /// <summary>
        /// Decide whether the run reached a statistically stationary state.
        ///
        /// This deliberately does not say "converged" without qualification. The two halves
        /// of the averaging window are compared: if their means agree, the flow has stopped
        /// evolving in the mean, which is the strongest statement a transient method can
        /// make and is not the same as an iterative solver hitting a residual target.
        /// </summary>
        private static void Conclude(
            RunTelemetry telemetry, List<double> series, FluidX3dCaseMetadata metadata, long lastStep)
        {
            telemetry.Steps = (int)Math.Min(lastStep, int.MaxValue);
            telemetry.PhysicalTime = metadata.TimeAt(lastStep);

            if (series.Any(double.IsNaN) || series.Any(double.IsInfinity))
            {
                telemetry.Verdict = ConvergenceVerdict.Diverged;
                telemetry.Message =
                    "The solution went non-finite. Lower the target lattice velocity, or use a smaller cell: " +
                    "the relaxation time is on its stability limit at urban resolutions.";
                return;
            }

            var window = series.Skip(Math.Max(0, (int)(series.Count * metadata.WashoutFraction))).ToList();
            if (window.Count < 4)
            {
                telemetry.Verdict = ConvergenceVerdict.Unknown;
                telemetry.Message =
                    $"Only {window.Count} snapshot(s) fell after the washout period, which is too few to judge " +
                    "whether the flow settled. Lengthen the run or ask for more snapshots.";
                return;
            }

            var half = window.Count / 2;
            var early = window.Take(half).Average();
            var late = window.Skip(half).Average();
            var drift = Math.Abs(late - early) / Math.Max(Math.Abs(late), 1e-9);

            if (drift < 0.01)
            {
                telemetry.Verdict = ConvergenceVerdict.Converged;
                telemetry.Message =
                    $"Statistically stationary: the bulk speed drifted {drift:P2} across the averaging window. " +
                    "The time-averaged field is meaningful as a steady equivalent.";
            }
            else if (drift < 0.05)
            {
                telemetry.Verdict = ConvergenceVerdict.Converging;
                telemetry.Message =
                    $"Nearly stationary: the bulk speed still drifted {drift:P1} across the averaging window. " +
                    "Extend the physical duration for a cleaner mean.";
            }
            else
            {
                telemetry.Verdict = ConvergenceVerdict.Stalled;
                telemetry.Message =
                    $"The flow was still developing at the end of the run: the bulk speed drifted {drift:P1} " +
                    "across the averaging window. The average is not a steady answer yet - the run needs to be " +
                    "longer, by roughly the factor the drift is above one percent.";
            }
        }

        // ---- plumbing ---------------------------------------------------------------

        private FluidX3dRuntimeInfo RequireRuntime()
        {
            var runtime = _toolchain.Runtime;
            if (runtime == null || !runtime.IsUsable)
                throw new InvalidOperationException(runtime?.Detail ?? "FluidX3D is not configured.");
            return runtime;
        }

        private static FluidX3dCaseMetadata RequireMetadata(string caseDirectory)
        {
            var metadata = FluidX3dCaseMetadata.Load(caseDirectory);
            if (metadata?.Lattice == null)
            {
                throw new InvalidOperationException(
                    $"{caseDirectory} holds no generated FluidX3D case. Write the case before meshing or solving.");
            }
            return metadata;
        }

        /// <summary>The physical times the run left snapshots at, so results components can offer them.</summary>
        private static void PopulateCaseTimes(CaseHandle caseHandle, FluidX3dCaseMetadata metadata)
        {
            caseHandle.Times.Clear();
            caseHandle.AvailableFields.Clear();

            foreach (var field in new[] { "u", "rho", "T" })
            {
                var snapshots = FluidX3dVtkReader.Discover(caseHandle.Directory, field);
                if (snapshots.Count == 0) continue;

                caseHandle.AvailableFields.Add(field);

                foreach (var snapshot in snapshots)
                {
                    var time = metadata.TimeAt(snapshot.Step);
                    if (!caseHandle.Times.Contains(time))
                        caseHandle.Times.Add(time);
                }
            }

            caseHandle.Times.Sort();
        }

        private static void WriteRunLog(string caseDirectory, string log)
        {
            try { File.WriteAllText(Path.Combine(caseDirectory, "log.solve"), log ?? string.Empty); }
            catch (IOException) { /* the log is a convenience, never a reason to fail the run */ }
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
