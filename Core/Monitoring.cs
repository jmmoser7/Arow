using System.Threading;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>Sink for progress + log output from a long-running engine operation.</summary>
    public interface IProgressSink
    {
        /// <summary>Report fractional progress in [0,1] with a short status line.</summary>
        void Report(double fraction, string status);

        /// <summary>Append a raw log line (engine stdout/stderr).</summary>
        void Log(string line);
    }

    /// <summary>
    /// Extends <see cref="IProgressSink"/> with residual streaming and cancellation for
    /// the <see cref="ISolverProvider.Solve"/> loop, so components can show live
    /// convergence and respond to user cancel without freezing the canvas.
    /// </summary>
    public interface ISolveMonitor : IProgressSink
    {
        CancellationToken Cancellation { get; }

        /// <summary>Push the latest residual snapshot (the monitor may be polled by the UI).</summary>
        void ReportResiduals(Residuals snapshot);
    }

    /// <summary>No-op sink for headless/best-effort calls.</summary>
    public sealed class NullProgressSink : IProgressSink
    {
        public static readonly NullProgressSink Instance = new NullProgressSink();
        public void Report(double fraction, string status) { }
        public void Log(string line) { }
    }
}
