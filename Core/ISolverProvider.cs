using System.Collections.Generic;
using System.Threading;
using Rhino.Geometry;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>Declares what a given engine can do, so components can adapt UI/validation.</summary>
    public sealed class SolverCapabilities
    {
        public bool SupportsBuoyancy { get; set; }
        public bool SupportsTransient { get; set; }
        public bool SupportsGpu { get; set; }
        public bool SupportsMultiDirection { get; set; }
        /// <summary>LBM engines do not need watertight geometry; RANS meshing typically does.</summary>
        public bool RequiresWatertightGeometry { get; set; } = true;
        public StudyType[] SupportedStudies { get; set; } = new[] { StudyType.SteadyWind };
    }

    /// <summary>
    /// Everything an engine needs to lay down a case directory: the domain, boundary
    /// conditions, meshing recipe, and solver/run configuration.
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

        SolverCapabilities Capabilities { get; }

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
