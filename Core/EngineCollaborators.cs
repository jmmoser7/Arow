using System.Collections.Generic;
using System.Threading;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Core
{
    /// <summary>
    /// Decides how an engine will divide the domain into cells, and what that will cost,
    /// before anything is written or run.
    /// </summary>
    public interface IDiscretizationPlanner
    {
        DiscretizationPlan Plan(CaseIntent intent);
    }

    /// <summary>What an emitter left on disk, and what it depends on.</summary>
    public sealed class CaseArtifacts
    {
        public string CaseDirectory { get; set; }

        /// <summary>Files written, relative to the case directory.</summary>
        public List<string> Files { get; } = new List<string>();

        /// <summary>
        /// Identifies the configuration these artifacts encode. An engine whose case is
        /// compiled uses this to decide whether an existing binary can be reused, which is
        /// the difference between a run starting in seconds and in minutes.
        /// </summary>
        public string Fingerprint { get; set; }

        public List<string> Warnings { get; } = new List<string>();
    }

    /// <summary>
    /// Turns an intent into whatever the engine reads: dictionaries for a declarative
    /// solver, generated source for one that has to be compiled.
    /// </summary>
    public interface ICaseEmitter
    {
        CaseArtifacts Emit(
            CaseIntent intent,
            DiscretizationPlan plan,
            BoundaryLayout boundaries,
            string caseDirectory,
            IProgressSink progress);
    }

    /// <summary>
    /// Gets the engine ready and then runs it.
    ///
    /// The two steps are separate because what happens in between differs completely:
    /// a finite-volume code meshes, a code-generated one compiles. Both are slow, both
    /// can fail on their own terms, and both produce a committed discretization the run
    /// then uses.
    /// </summary>
    public interface IEngineLauncher
    {
        /// <summary>Mesh, compile, or otherwise make the case runnable.</summary>
        MeshHandle Prepare(
            CaseHandle caseHandle,
            CaseIntent intent,
            DiscretizationPlan plan,
            IProgressSink progress,
            CancellationToken cancellation);

        /// <summary>Run the solver to completion, streaming progress.</summary>
        RunTelemetry Run(
            CaseHandle caseHandle,
            CaseIntent intent,
            ISolveMonitor monitor,
            CancellationToken cancellation);
    }

    /// <summary>What to read back from a solved case.</summary>
    public sealed class FieldReadRequest
    {
        /// <summary>The quantity wanted. Preferred over <see cref="EngineFieldName"/>.</summary>
        public CanonicalField? Canonical { get; set; }

        /// <summary>An engine-native field name, for reading something the vocabulary does not name.</summary>
        public string EngineFieldName { get; set; }

        /// <summary>Time to read at. Null means the latest.</summary>
        public double? Time { get; set; }

        /// <summary>Where to sample. Null or empty means native cell centres.</summary>
        public IReadOnlyList<Point3d> SamplePoints { get; set; }

        /// <summary>Whether to return one moment or a mean over a window.</summary>
        public FieldAveraging Averaging { get; set; } = FieldAveraging.Instantaneous;

        /// <summary>Start of the averaging window in physical seconds.</summary>
        public double? WindowStart { get; set; }

        /// <summary>End of the averaging window in physical seconds.</summary>
        public double? WindowEnd { get; set; }
    }

    /// <summary>Reads results out of a solved case and names them neutrally.</summary>
    public interface IResultSource
    {
        /// <summary>What this engine calls each quantity.</summary>
        IFieldVocabulary Vocabulary { get; }

        FieldResult Read(CaseHandle caseHandle, FieldReadRequest request);
    }

    /// <summary>Finds the engine on this machine and reports what it found.</summary>
    public interface IToolchainProbe
    {
        /// <summary>True when the engine can be run. <paramref name="detail"/> explains why not.</summary>
        bool IsAvailable(out string detail);

        /// <summary>What was found, for the install/diagnostics components.</summary>
        string Describe();
    }
}
