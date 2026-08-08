using System.Collections.Generic;
using System.Threading;
using Rhino.Geometry;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>
    /// Everything an engine needs to lay down a case directory: the domain, boundary
    /// conditions, meshing recipe, and solver/run configuration.
    ///
    /// Superseded by <see cref="CaseIntent"/>, which states the same case without assuming
    /// an OpenFOAM-shaped realization. Kept as the wire format the existing components
    /// build, and convertible in both directions while they migrate.
    /// </summary>
    public sealed class CaseSetup
    {
        /// <summary>Root project directory under which the case folder is created.</summary>
        public string ProjectDirectory { get; set; }

        /// <summary>Case name (becomes the case sub-folder).</summary>
        public string Name { get; set; } = "case";

        public AeroDomain Domain { get; set; }
        public List<BoundaryCondition> BoundaryConditions { get; } = new List<BoundaryCondition>();
        public MeshSpec Mesh { get; set; }
        public SolverConfig Solver { get; set; }
        public RunConfig Run { get; set; }

        /// <summary>
        /// Restate this setup as an engine-neutral intent. The solver and run
        /// configurations are split along their real seam: physics and the question being
        /// asked become the study intent, fluid constants become fluid properties, and the
        /// compute budget stays in <see cref="RunConfig"/>.
        /// </summary>
        public CaseIntent ToIntent()
        {
            var solver = Solver ?? new SolverConfig();
            var run = Run ?? new RunConfig();

            var intent = new CaseIntent
            {
                ProjectDirectory = ProjectDirectory,
                Name = Name,
                Engine = solver.Engine,
                Domain = Domain ?? Mesh?.Domain,
                Fluid = new FluidProperties
                {
                    KinematicViscosity = solver.KinematicViscosity,
                    Density = solver.Density,
                    ThermalExpansion = solver.ThermalExpansion,
                    ReferenceTemperature = solver.ReferenceTemperature,
                    Gravity = solver.Gravity,
                },
                Study = new StudyIntent
                {
                    Type = solver.Study,
                    Turbulence = solver.Turbulence,
                    SchemePreset = solver.SchemePreset,
                    PhysicalDuration = run.EndTime,
                    WashoutFraction = run.WashoutFraction,
                },
                Run = run,

                // The lattice-velocity target is a run-level dial on the canvas but an
                // engine-specific knob underneath, so it lands in the settings bag the
                // lattice engines already read rather than in the neutral contract.
                Advanced = run.ApplyEngineOverrides(solver.Advanced),
                Resolution = Mesh?.ToIntent(),
            };

            intent.Boundaries.AddRange(BoundaryConditions);

            if (Mesh != null)
                intent.Geometry.AddRange(Mesh.Geometry);

            if (run.WriteInterval > 0 && run.MaxIterations > 0)
                intent.Output.SnapshotCount = System.Math.Max(1, run.MaxIterations / run.WriteInterval);

            return intent;
        }

        /// <summary>Rebuild a setup from an intent, for providers that still consume the old shape.</summary>
        public static CaseSetup FromIntent(CaseIntent intent)
        {
            if (intent == null) return null;

            var setup = new CaseSetup
            {
                ProjectDirectory = intent.ProjectDirectory,
                Name = intent.Name,
                Domain = intent.Domain,
                Run = intent.Run,
                Solver = new SolverConfig
                {
                    Engine = intent.Engine,
                    Study = intent.Study?.Type ?? StudyType.SteadyWind,
                    Turbulence = intent.Study?.Turbulence ?? TurbulenceModel.KOmegaSst,
                    SchemePreset = intent.Study?.SchemePreset ?? "balanced",
                    KinematicViscosity = intent.Fluid?.KinematicViscosity ?? 1.5e-5,
                    Density = intent.Fluid?.Density ?? 1.225,
                    Gravity = intent.Fluid?.Gravity ?? 9.81,
                    ReferenceTemperature = intent.Fluid?.ReferenceTemperature ?? 293.15,
                    ThermalExpansion = intent.Fluid?.ThermalExpansion ?? 3.43e-3,
                    Advanced = intent.Advanced,
                },
                Mesh = MeshSpec.FromIntent(intent.Resolution, intent.Geometry),
            };

            setup.BoundaryConditions.AddRange(intent.Boundaries);
            return setup;
        }
    }

    /// <summary>
    /// The engine-agnostic abstraction at the heart of AeroGH. Concrete providers
    /// (OpenFOAM, OpenLB, FluidX3D, FFD) implement this; everything above the line
    /// (components, UI) is engine-neutral. Implementations isolate the engine behind a
    /// process/CLI boundary.
    /// </summary>
    public interface ISolverProvider
    {
        SolverEngine Engine { get; }

        string DisplayName { get; }

        EngineCapabilities Capabilities { get; }

        /// <summary>True if the engine is installed and runnable. <paramref name="detail"/> explains why not.</summary>
        bool IsAvailable(out string detail);

        /// <summary>Write the case directory (dictionaries, BCs, control). Does not mesh or solve.</summary>
        CaseHandle WriteCase(CaseSetup setup, IProgressSink progress);

        /// <summary>Generate the mesh into the case directory and return a handle + report.</summary>
        MeshHandle Mesh(CaseHandle caseHandle, MeshSpec spec, IProgressSink progress, CancellationToken cancellation);

        /// <summary>Run the solver, streaming residuals/progress and honoring cancellation.</summary>
        void Solve(CaseHandle caseHandle, SolverConfig solver, RunConfig run, ISolveMonitor monitor, CancellationToken cancellation);

        /// <summary>
        /// Read a field back, optionally at a specific time and optionally sampled at the
        /// given points (otherwise at native cell centers).
        /// </summary>
        FieldResult ReadField(CaseHandle caseHandle, string field, double? time, IReadOnlyList<Point3d> samplePoints);
    }
}
