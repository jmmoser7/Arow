using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// FluidX3D lattice-Boltzmann provider. LBM is explicit and time-accurate by
    /// construction, so this engine's natural output is a stream of snapshots rather
    /// than a converged steady state — which is what makes the live view possible.
    /// The engine runs as a child process; AeroGH only writes its case and reads its
    /// frames.
    /// </summary>
    public sealed class FluidX3dProvider : ISolverProvider, ITransientSolverProvider
    {
        private readonly FluidX3dRunner _runner = new FluidX3dRunner();

        public SolverEngine Engine => SolverEngine.FluidX3D;

        public string DisplayName => "FluidX3D";

        public SolverCapabilities Capabilities { get; } = new SolverCapabilities
        {
            SupportsBuoyancy = false,
            SupportsTransient = true,
            SupportsGpu = true,
            SupportsMultiDirection = false,
            // Voxelisation only needs a surface to ray-cast against, not a closed solid.
            RequiresWatertightGeometry = false,
            SupportedStudies = new[]
            {
                StudyType.TransientWind,
                StudyType.SteadyWind,
                StudyType.NaturalVentilation,
            },
        };

        public bool SupportsLivePreview => true;

        public bool IsAvailable(out string detail)
            => FluidX3dRunner.TryDetect(out _, out detail);

        // ---- case setup ------------------------------------------------------

        public CaseHandle WriteCase(CaseSetup setup, IProgressSink progress)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var solver = setup.Solver ?? new SolverConfig();
            var run = setup.Run ?? new RunConfig();
            var projectDirectory = ResolveProjectDirectory(setup.ProjectDirectory);
            var caseName = string.IsNullOrWhiteSpace(setup.Name) ? "case" : setup.Name;
            var caseDirectory = Path.Combine(projectDirectory, caseName);

            progress?.Report(0.05, "Writing FluidX3D case...");
            FluidX3dCaseWriter.EnsureLayout(caseDirectory);

            var plan = ResolvePlan(caseDirectory, setup);
            var inflow = FluidX3dCaseWriter.ResolveInflow(setup.BoundaryConditions);
            if (inflow == null && setup.BoundaryConditions.Count > 0)
            {
                throw new InvalidOperationException(
                    "FluidX3D needs an inflow boundary. Connect an ABL Inflow or Uniform Inflow component.");
            }

            var options = OptionsFrom(setup.Solver?.Advanced) ?? new TransientOptions();

            FluidX3dCaseWriter.WriteCaseConfig(
                caseDirectory,
                caseName,
                plan,
                inflow ?? DefaultInflow(),
                solver,
                run,
                options);

            FluidX3dCaseWriter.WriteBridgeSource(Path.Combine(caseDirectory, FluidX3dCaseWriter.BridgeDirectoryName));
            FluidX3dCaseWriter.WriteCaseReadme(caseDirectory, plan, inflow);

            progress?.Report(0.1, $"Case ready ({plan.CellCount:N0} cells)");

            return new CaseHandle
            {
                Directory = caseDirectory,
                Name = caseName,
                Engine = SolverEngine.FluidX3D,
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

            var caseDirectory = caseHandle.Directory;
            if (string.IsNullOrWhiteSpace(caseDirectory))
                throw new InvalidOperationException("CaseHandle.Directory is empty.");

            FluidX3dCaseWriter.EnsureLayout(caseDirectory);

            var report = new List<string>();
            progress?.Report(0.1, "Planning lattice...");
            var plan = FluidX3dLatticePlan.Create(spec, report);

            cancellation.ThrowIfCancellationRequested();

            progress?.Report(0.4, "Exporting geometry...");
            var stlPath = Path.Combine(caseDirectory, FluidX3dGeometry.StlFileName);
            var geometry = FluidX3dGeometry.ExportBinaryStl(spec.Geometry, stlPath);
            plan.GeometryBounds = geometry.Bounds;
            plan.TriangleCount = geometry.TriangleCount;

            progress?.Report(0.8, "Writing lattice plan...");
            plan.Save(caseDirectory);

            report.Insert(0, $"Lattice: {plan.Nx} x {plan.Ny} x {plan.Nz} = {plan.CellCount:N0} cells");
            report.Add($"Cell size: {plan.CellSize:0.###} m");
            report.Add($"Geometry: {plan.TriangleCount:N0} triangles");
            report.Add($"Estimated VRAM: {plan.EstimatedVramMb:N0} MB (D3Q19, FP16S)");
            report.Add("Lattice-Boltzmann voxelises on the GPU; no mesh quality check applies.");

            progress?.Report(1.0, $"Lattice ready ({plan.CellCount:N0} cells)");

            var handle = new MeshHandle
            {
                CaseDirectory = caseDirectory,
                Engine = SolverEngine.FluidX3D,
                CellCount = plan.CellCount,
                IsValid = true,
                Preview = FluidX3dGeometry.BuildDomainPreview(plan.Domain),
            };
            handle.Report.AddRange(report);
            return handle;
        }

        // ---- solving ---------------------------------------------------------

        public void Solve(
            CaseHandle caseHandle,
            SolverConfig solver,
            RunConfig run,
            ISolveMonitor monitor,
            CancellationToken cancellation)
        {
            var options = new TransientOptions { LivePreview = false };
            SolveTransient(caseHandle, solver, run, options, null, monitor, cancellation);
        }

        public void SolveTransient(
            CaseHandle caseHandle,
            SolverConfig solver,
            RunConfig run,
            TransientOptions options,
            ILiveFrameSink frames,
            ISolveMonitor monitor,
            CancellationToken cancellation)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));

            EnsureAvailable();

            options = options ?? new TransientOptions();
            run = run ?? new RunConfig();
            solver = solver ?? new SolverConfig();

            var caseDirectory = caseHandle.Directory;
            if (string.IsNullOrWhiteSpace(caseDirectory) || !Directory.Exists(caseDirectory))
                throw new InvalidOperationException("The FluidX3D case directory does not exist. Re-run Auto Mesh.");

            var token = monitor?.Cancellation ?? cancellation;
            var sink = (IProgressSink)monitor ?? NullProgressSink.Instance;

            var wantsFrames = options.LivePreview && frames != null && frames.WantsFrames;
            var stream = new FluidX3dFrameStream(FluidX3dCaseWriter.LiveDirectory(caseDirectory));

            var endTime = run.EndTime ?? 0.0;
            var residuals = new Residuals();
            FluidX3dStatus latest = null;
            FluidX3dStatus ready = null;
            string engineError = null;

            void OnLine(string line)
            {
                sink.Log(line);

                if (!FluidX3dStatus.TryParse(line, out var status))
                    return;

                switch (status.Kind)
                {
                    case FluidX3dStatus.StatusKind.Error:
                        engineError = status.Message;
                        return;

                    case FluidX3dStatus.StatusKind.Ready:
                        ready = status;
                        latest = status;
                        // The time step is derived, not chosen, so it is the first thing
                        // to check when a run turns out to cover less time than expected.
                        sink.Log($"FluidX3D lattice: {status.CellCount:N0} cells at " +
                                 $"{status.CellSize:0.###} m, dt {status.TimeStep:0.#####} s, " +
                                 $"tau {status.Tau:0.####}");
                        sink.Report(0.05, status.ToDisplayString());
                        return;

                    case FluidX3dStatus.StatusKind.Step:
                    case FluidX3dStatus.StatusKind.Done:
                        latest = status;
                        // Peak speed is the useful live health signal for an explicit
                        // scheme: it climbs smoothly, then blows up if the run goes
                        // unstable. Recording it gives the convergence tools a series.
                        residuals.Append("u_max", status.MaxSpeed);
                        residuals.Iterations = (int)Math.Min(status.Step, int.MaxValue);
                        monitor?.ReportResiduals(residuals);
                        sink.Report(Fraction(status, endTime, run.MaxIterations), status.ToDisplayString());
                        return;
                }
            }

            void OnTick()
            {
                if (!wantsFrames)
                    return;

                var frame = stream.TryTakeNewest();
                if (frame != null)
                    frames.Publish(frame);
            }

            sink.Report(0.02, "Starting FluidX3D...");
            var result = _runner.Run(caseDirectory, OnLine, OnTick, token);

            if (!string.IsNullOrWhiteSpace(engineError))
                throw new InvalidOperationException("FluidX3D reported: " + engineError);

            if (!result.Cancelled && result.ExitCode != 0)
            {
                var diagnosis = AeroDiagnostics.Translate(result.Log, SolverEngine.FluidX3D);
                throw new InvalidOperationException(
                    $"FluidX3D exited with code {result.ExitCode}. {diagnosis}");
            }

            // The bridge flushes a final frame on the way out; pick it up so the last
            // thing the user saw in the viewport is also what the outputs contain.
            if (wantsFrames)
            {
                var closing = stream.TryTakeNewest()
                    ?? FluidX3dFrameStream.ReadNewestFrom(FluidX3dCaseWriter.ExportDirectory(caseDirectory));
                if (closing != null)
                    frames.Publish(closing);
            }

            residuals.Verdict = result.Cancelled ? ConvergenceVerdict.Unknown : ConvergenceVerdict.Converged;
            residuals.Message = BuildSummary(latest, ready, result.Cancelled, stream.FramesRead);
            monitor?.ReportResiduals(residuals);
            monitor?.Report(1.0, result.Cancelled ? "Stopped" : "Finished");

            caseHandle.Study = solver.Study;
            caseHandle.Solved = true;
            caseHandle.LastRun = DateTime.UtcNow;
            PopulateCaseMetadata(caseHandle, latest);
        }

        private static double Fraction(FluidX3dStatus status, double endTime, int maxSteps)
        {
            if (endTime > 0 && status.Time > 0)
                return Math.Min(0.99, status.Time / endTime);
            if (maxSteps > 0 && status.Step > 0)
                return Math.Min(0.99, status.Step / (double)maxSteps);
            return 0.5;
        }

        private static string BuildSummary(
            FluidX3dStatus latest,
            FluidX3dStatus ready,
            bool cancelled,
            int framesRead)
        {
            var verb = cancelled ? "Stopped" : "Completed";
            if (latest == null)
                return $"{verb} before the solver reported any steps.";

            var summary = $"{verb} after {latest.Step:N0} steps ({latest.Time:0.##} s simulated, " +
                          $"{framesRead:N0} live frames, peak {latest.MaxSpeed:0.##} m/s).";

            if (ready != null && ready.TimeStep > 0)
                summary += $" Lattice {ready.CellSize:0.###} m, time step {ready.TimeStep:0.#####} s.";

            return summary;
        }

        private static void PopulateCaseMetadata(CaseHandle caseHandle, FluidX3dStatus latest)
        {
            caseHandle.AvailableFields.Clear();
            caseHandle.AvailableFields.Add("U");

            var exportDirectory = FluidX3dCaseWriter.ExportDirectory(caseHandle.Directory);
            var final = Path.Combine(exportDirectory, "final.afx");
            if (File.Exists(final))
            {
                try
                {
                    var frame = FluidX3dFrameCodec.Read(final);
                    if (frame.Pressure != null)
                        caseHandle.AvailableFields.Add("p");

                    caseHandle.Times.Clear();
                    caseHandle.Times.Add(frame.Time);
                    return;
                }
                catch (IOException) { }
                catch (InvalidDataException) { }
            }

            if (latest != null)
            {
                caseHandle.Times.Clear();
                caseHandle.Times.Add(latest.Time);
            }
        }

        // ---- reading results -------------------------------------------------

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

            var frame = LoadFrame(caseHandle, time);
            if (frame == null)
            {
                throw new InvalidOperationException(
                    "No FluidX3D result frames were found for this case. Run Transient Simulation first.");
            }

            var isPressure = field.Trim().Equals("p", StringComparison.OrdinalIgnoreCase);
            if (isPressure && frame.Pressure == null)
            {
                throw new InvalidOperationException(
                    "This run did not export pressure. Enable pressure export on the Transient Simulation component.");
            }

            var result = samplePoints == null || samplePoints.Count == 0
                ? frame.ToFieldResult(isPressure ? "p" : field)
                : SampleAt(frame, field, isPressure, samplePoints);

            result.Source = caseHandle;
            return result;
        }

        private static FieldResult SampleAt(
            TransientFrame frame,
            string field,
            bool isPressure,
            IReadOnlyList<Point3d> samplePoints)
        {
            var result = new FieldResult
            {
                FieldName = field,
                Kind = isPressure ? FieldKind.Pressure : FieldKind.Velocity,
                IsVector = !isPressure,
                Time = frame.Time,
                Bounds = frame.Bounds,
            };

            foreach (var point in samplePoints)
            {
                result.Points.Add(point);

                if (isPressure)
                {
                    result.Scalars.Add(SamplePressure(frame, point));
                    continue;
                }

                frame.TrySampleVelocity(point, out var velocity);
                result.Vectors.Add(velocity);
                result.Scalars.Add(velocity.Length);
            }

            return result;
        }

        private static double SamplePressure(TransientFrame frame, Point3d point)
        {
            if (frame.Pressure == null || frame.Spacing <= 0)
                return 0.0;

            var i = Clamp((int)Math.Round((point.X - frame.Origin.X) / frame.Spacing), frame.Nx);
            var j = Clamp((int)Math.Round((point.Y - frame.Origin.Y) / frame.Spacing), frame.Ny);
            var k = Clamp((int)Math.Round((point.Z - frame.Origin.Z) / frame.Spacing), frame.Nz);
            return frame.PressureAt(i, j, k);
        }

        private static int Clamp(int value, int count)
            => value < 0 ? 0 : (value > count - 1 ? count - 1 : value);

        private static TransientFrame LoadFrame(CaseHandle caseHandle, double? time)
        {
            var exportDirectory = FluidX3dCaseWriter.ExportDirectory(caseHandle.Directory);
            var liveDirectory = FluidX3dCaseWriter.LiveDirectory(caseHandle.Directory);

            if (time.HasValue)
            {
                TransientFrame closest = null;
                var bestDelta = double.MaxValue;

                foreach (var path in FluidX3dFrameStream.ListFrames(exportDirectory)
                             .Concat(FluidX3dFrameStream.ListFrames(liveDirectory)))
                {
                    try
                    {
                        var candidate = FluidX3dFrameCodec.Read(path);
                        var delta = Math.Abs(candidate.Time - time.Value);
                        if (delta < bestDelta)
                        {
                            bestDelta = delta;
                            closest = candidate;
                        }
                    }
                    catch (IOException) { }
                    catch (InvalidDataException) { }
                }

                if (closest != null)
                    return closest;
            }

            return FluidX3dFrameStream.ReadNewestFrom(exportDirectory, liveDirectory);
        }

        // ---- helpers ---------------------------------------------------------

        private void EnsureAvailable()
        {
            if (!IsAvailable(out var detail))
                throw new InvalidOperationException(detail);
        }

        private static FluidX3dLatticePlan ResolvePlan(string caseDirectory, CaseSetup setup)
        {
            if (setup.Mesh != null && (setup.Mesh.Domain != null || setup.Mesh.Geometry.Count > 0))
                return FluidX3dLatticePlan.Create(setup.Mesh, null);

            if (FluidX3dLatticePlan.TryLoad(caseDirectory, out var stored))
                return stored;

            if (setup.Domain != null)
            {
                var spec = new MeshSpec { Domain = setup.Domain };
                return FluidX3dLatticePlan.Create(spec, null);
            }

            throw new InvalidOperationException(
                "This case has no FluidX3D lattice. Run Auto Mesh with Engine set to FluidX3D first.");
        }

        /// <summary>Advanced settings can override live-preview behaviour without new inputs.</summary>
        private static TransientOptions OptionsFrom(AeroSettings settings)
        {
            if (settings == null)
                return null;

            var options = new TransientOptions();
            if (settings.TryGet<bool>("livePreview", out var live)) options.LivePreview = live;
            if (settings.TryGet<double>("frameRateHz", out var hz)) options.TargetFrameRateHz = hz;
            if (settings.TryGet<int>("downsample", out var stride)) options.Downsample = stride;
            if (settings.TryGet<int>("maxPreviewCells", out var cells)) options.MaxPreviewCells = cells;
            if (settings.TryGet<bool>("exportPressure", out var pressure)) options.ExportPressure = pressure;
            return options;
        }

        private static FluidX3dCaseWriter.InflowSpec DefaultInflow() => new FluidX3dCaseWriter.InflowSpec
        {
            Velocity = new Vector3d(0, -5, 0),
            IsAtmosphericProfile = false,
            Description = "Default 5 m/s inflow from north (no inflow boundary was supplied)",
        };

        private static string ResolveProjectDirectory(string projectDirectory)
            => string.IsNullOrWhiteSpace(projectDirectory)
                ? Path.Combine(Path.GetTempPath(), "AeroGH")
                : projectDirectory;
    }
}
