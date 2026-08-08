using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// FluidX3D lattice-Boltzmann provider: the fast preview tier.
    ///
    /// It answers a different question from the OpenFOAM path and is worth having for
    /// exactly that reason. A GPU lattice solve turns around in minutes where a meshed RANS
    /// solve takes hours, which is the difference between comparing massing options while
    /// the decision is still open and confirming one afterwards. What it gives up is stated
    /// rather than glossed: no roughness length, no wall functions, no local refinement, and
    /// a steady answer that is a time average rather than a converged state.
    /// </summary>
    public sealed class FluidX3dProvider : ISolverProvider
    {
        private readonly FluidX3dToolchain _toolchain = new FluidX3dToolchain();

        private readonly IDiscretizationPlanner _planner;
        private readonly ICaseEmitter _emitter;
        private readonly IEngineLauncher _launcher;
        private readonly IResultSource _results;

        public FluidX3dProvider()
        {
            _planner = new FluidX3dPlanner();
            _emitter = new FluidX3dSetupEmitter(_toolchain);
            _launcher = new FluidX3dLauncher(_toolchain);
            _results = new FluidX3dResultSource();
        }

        public SolverEngine Engine => SolverEngine.FluidX3D;

        public string DisplayName => "FluidX3D";

        public EngineCapabilities Capabilities { get; } = new EngineCapabilities
        {
            SupportedStudies = new[] { StudyType.SteadyWind, StudyType.TransientWind },

            // Inherently transient: a "steady" answer is a mean over a window, which the
            // capability notes spell out on every solve rather than leaving to be inferred.
            SupportsSteadyState = false,
            SupportsTransient = true,
            SupportsBuoyancy = false,
            SupportsMultiDirection = true,

            Discretization = DiscretizationStrategy.UniformLattice,
            SupportsLocalRefinement = false,
            SupportsPrismLayers = false,

            // The lattice is laid along the domain's own frame, so a rotated tunnel is not
            // wasteful - but the geometry staircases differently for each wind direction,
            // which is a real difference between directions and is reported as one.
            SupportsNonAxisAlignedDomain = false,
            RequiresWatertightGeometry = true,

            // Only no-slip bounce-back exists. There is nothing to attach a roughness length
            // or a wall function to, so near-ground speeds are systematically off.
            SupportsWallFunctions = false,
            SupportsRoughnessZ0 = false,

            SupportsGpu = true,
            RequiresCompile = true,
            Tier = FidelityTier.Preview,

            SupportedBoundaryKinds = new[]
            {
                BoundaryKind.AblInflow,
                BoundaryKind.UniformInflow,
                BoundaryKind.Outlet,
                BoundaryKind.Wall,
                BoundaryKind.Ground,
            },
        };

        public bool IsAvailable(out string detail) => _toolchain.IsAvailable(out detail);

        public CaseHandle WriteCase(CaseSetup setup, IProgressSink progress)
        {
            if (setup == null) throw new ArgumentNullException(nameof(setup));

            var intent = setup.ToIntent();
            intent.Engine = SolverEngine.FluidX3D;

            // A transient engine reaches a steady answer by averaging, and the emitter sizes
            // the run and the snapshot count from that. Recording it on the intent keeps the
            // result labelled correctly all the way out to the canvas.
            if (intent.Study != null)
                intent.Study.SteadyStrategy = SteadyStrategy.TimeAveraged;

            var caseName = string.IsNullOrWhiteSpace(intent.Name) ? "case" : intent.Name;
            var caseDir = Path.Combine(ResolveProjectDirectory(intent.ProjectDirectory), caseName);

            var boundaries = BoundaryResolver.Resolve(intent.Domain, intent.Boundaries);
            var plan = _planner.Plan(intent);

            var artifacts = _emitter.Emit(intent, plan, boundaries, caseDir, progress);
            foreach (var warning in artifacts.Warnings)
                progress?.Log(warning);

            return new CaseHandle
            {
                Directory = caseDir,
                Name = caseName,
                Engine = SolverEngine.FluidX3D,
                Study = intent.Study?.Type ?? StudyType.SteadyWind,
                Solved = false,
            };
        }

        /// <summary>
        /// Commit the discretization. On this engine that means compiling the generated
        /// case: the lattice itself was decided when the cell size was, so there is no
        /// mesher to run and nothing about the grid that can fail here.
        /// </summary>
        public MeshHandle Mesh(
            CaseHandle caseHandle,
            MeshSpec spec,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            EnsureAvailable();

            var intent = new CaseIntent
            {
                Engine = SolverEngine.FluidX3D,
                Domain = spec?.Domain,
                Resolution = spec?.ToIntent(),
            };
            if (spec != null)
                intent.Geometry.AddRange(spec.Geometry);

            return _launcher.Prepare(caseHandle, intent, _planner.Plan(intent), progress, cancellation);
        }

        public void Solve(
            CaseHandle caseHandle,
            SolverConfig solver,
            RunConfig run,
            ISolveMonitor monitor,
            CancellationToken cancellation)
        {
            EnsureAvailable();

            var setup = new CaseSetup
            {
                Solver = solver ?? new SolverConfig(),
                Run = run ?? new RunConfig(),
            };

            var intent = setup.ToIntent();
            intent.Engine = SolverEngine.FluidX3D;
            if (intent.Study != null)
                intent.Study.SteadyStrategy = SteadyStrategy.TimeAveraged;

            _launcher.Run(caseHandle, intent, monitor, cancellation);
        }

        /// <summary>
        /// Read a field back. A steady study returns the mean over the post-washout window
        /// rather than the last frame, because on this engine the last frame is one moment
        /// of a turbulent flow and would change every run.
        /// </summary>
        public FieldResult ReadField(
            CaseHandle caseHandle,
            string field,
            double? time,
            IReadOnlyList<Point3d> samplePoints)
        {
            if (string.IsNullOrWhiteSpace(field))
                throw new ArgumentException("Field name is required.", nameof(field));

            var wantsMean = !time.HasValue &&
                            (caseHandle?.Study ?? StudyType.SteadyWind) != StudyType.TransientWind;

            return _results.Read(caseHandle, new FieldReadRequest
            {
                EngineFieldName = field,
                Time = time,
                SamplePoints = samplePoints,
                Averaging = wantsMean ? FieldAveraging.TimeMean : FieldAveraging.Instantaneous,
            });
        }

        private void EnsureAvailable()
        {
            if (!IsAvailable(out var detail))
                throw new InvalidOperationException(detail);
        }

        private static string ResolveProjectDirectory(string projectDirectory)
            => string.IsNullOrWhiteSpace(projectDirectory)
                ? Path.Combine(Path.GetTempPath(), "AeroGH")
                : projectDirectory;
    }
}
