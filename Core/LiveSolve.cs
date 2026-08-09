using System.Threading;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>
    /// Receives frames from a running transient solve. Implementations are called from
    /// the engine's background thread, so they must be cheap and thread-safe: store the
    /// frame and let the UI thread pick it up, never block the solver.
    /// </summary>
    public interface ILiveFrameSink
    {
        /// <summary>
        /// False lets the engine skip exporting frames entirely (a headless batch run).
        /// Providers should honour this because frame export costs device-to-host copies.
        /// </summary>
        bool WantsFrames { get; }

        /// <summary>Hand over the newest snapshot. Older frames may be dropped.</summary>
        void Publish(TransientFrame frame);
    }

    /// <summary>How much detail a live run should stream back, independent of the physics.</summary>
    public sealed class TransientOptions
    {
        /// <summary>Stream frames while solving. When false the run is headless.</summary>
        public bool LivePreview { get; set; } = true;

        /// <summary>Frames per second of wall-clock time the engine should aim to export.</summary>
        public double TargetFrameRateHz { get; set; } = 8.0;

        /// <summary>Export every n-th cell per axis. 0 lets the engine pick from <see cref="MaxPreviewCells"/>.</summary>
        public int Downsample { get; set; }

        /// <summary>Upper bound on samples per exported frame, used to derive <see cref="Downsample"/>.</summary>
        public int MaxPreviewCells { get; set; } = 250_000;

        /// <summary>Include a solid mask so the viewport can hide samples inside geometry.</summary>
        public bool IncludeSolidMask { get; set; } = true;

        /// <summary>Also export gauge pressure with every frame (costs an extra readback).</summary>
        public bool ExportPressure { get; set; }

        public TransientOptions Duplicate() => (TransientOptions)MemberwiseClone();

        public override string ToString()
            => $"TransientOptions(live {LivePreview}, {TargetFrameRateHz:0.#} Hz, max {MaxPreviewCells:N0} cells)";
    }

    /// <summary>
    /// Optional capability an <see cref="ISolverProvider"/> can add on top of the base
    /// contract: run time-accurately and stream intermediate frames while solving.
    /// Components discover it by testing the resolved provider for this interface, so
    /// engines that cannot do it are simply skipped rather than special-cased.
    /// </summary>
    public interface ITransientSolverProvider
    {
        /// <summary>False when the engine can run transiently but cannot stream frames.</summary>
        bool SupportsLivePreview { get; }

        /// <summary>
        /// Run the case forward in time, publishing snapshots to <paramref name="frames"/>
        /// as they become available. Must return promptly once cancellation is requested.
        /// </summary>
        void SolveTransient(
            CaseHandle caseHandle,
            SolverConfig solver,
            RunConfig run,
            TransientOptions options,
            ILiveFrameSink frames,
            ISolveMonitor monitor,
            CancellationToken cancellation);
    }
}
