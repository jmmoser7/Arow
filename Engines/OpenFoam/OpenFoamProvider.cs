using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// OpenFOAM RANS provider (simpleFoam validated track).
    ///
    /// The work is done by collaborators - a planner, an emitter, a launcher and a result
    /// source - and this type only routes to them. Splitting it that way is what makes a
    /// second engine tractable: a lattice-Boltzmann backend shares the planning and result
    /// vocabulary shapes but replaces "write dictionaries" with "generate and compile
    /// source", and only the collaborator changes.
    /// </summary>
    public sealed class OpenFoamProvider : ISolverProvider
    {
        private readonly OpenFoamRunner _runner = new OpenFoamRunner();

        private readonly IToolchainProbe _toolchain;
        private readonly IDiscretizationPlanner _planner;
        private readonly ICaseEmitter _emitter;
        private readonly IEngineLauncher _launcher;
        private readonly IResultSource _results;

        public OpenFoamProvider()
        {
            _toolchain = new OpenFoamToolchain();
            _planner = new OpenFoamPlanner();
            _emitter = new OpenFoamCaseEmitter(_runner);
            _launcher = new OpenFoamLauncher(_runner);
            _results = new OpenFoamResultSource(_runner);
        }

        public SolverEngine Engine => SolverEngine.OpenFoam;

        public string DisplayName => "OpenFOAM";

        public EngineCapabilities Capabilities { get; } = new EngineCapabilities
        {
            SupportedStudies = new[]
            {
                StudyType.SteadyWind,
                StudyType.TransientWind,
                StudyType.Buoyancy,
                StudyType.NaturalVentilation,
            },
            SupportsSteadyState = true,
            SupportsTransient = true,
            SupportsBuoyancy = true,
            SupportsMultiDirection = true,

            Discretization = DiscretizationStrategy.BodyFittedUnstructured,
            SupportsLocalRefinement = true,
            SupportsPrismLayers = true,
            SupportsNonAxisAlignedDomain = true,
            RequiresWatertightGeometry = true,

            SupportsWallFunctions = true,
            SupportsRoughnessZ0 = true,

            SupportsGpu = false,
            RequiresCompile = false,
            Tier = FidelityTier.Engineering,

            // snappyHexMesh merges immersed geometry into one patch, so conditions attached
            // to the user's own surfaces have no patch of their own to land on yet.
            SupportedBoundaryKinds = new[]
            {
                BoundaryKind.AblInflow,
                BoundaryKind.UniformInflow,
                BoundaryKind.Outlet,
                BoundaryKind.Opening,
                BoundaryKind.Wall,
                BoundaryKind.Ground,
                BoundaryKind.Slip,
                BoundaryKind.Symmetry,
                BoundaryKind.Thermal,
            },
        };

        public bool IsAvailable(out string detail) => _toolchain.IsAvailable(out detail);

        public CaseHandle WriteCase(CaseSetup setup, IProgressSink progress)
        {
            if (setup == null)
                throw new ArgumentNullException(nameof(setup));

            var intent = setup.ToIntent();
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
                Engine = SolverEngine.OpenFoam,
                Study = intent.Study?.Type ?? StudyType.SteadyWind,
                Solved = false,
            };
        }

        public MeshHandle Mesh(
            CaseHandle caseHandle,
            MeshSpec spec,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            if (spec == null)
                throw new ArgumentNullException(nameof(spec));

            EnsureAvailable();

            var intent = new CaseIntent
            {
                Engine = SolverEngine.OpenFoam,
                Domain = spec.Domain,
                Resolution = spec.ToIntent(),
            };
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

            _launcher.Run(caseHandle, setup.ToIntent(), monitor, cancellation);
        }

        public FieldResult ReadField(
            CaseHandle caseHandle,
            string field,
            double? time,
            IReadOnlyList<Point3d> samplePoints)
        {
            if (string.IsNullOrWhiteSpace(field))
                throw new ArgumentException("Field name is required.", nameof(field));

            EnsureAvailable();

            return _results.Read(caseHandle, new FieldReadRequest
            {
                EngineFieldName = field,
                Time = time,
                SamplePoints = samplePoints,
            });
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
    }
}
