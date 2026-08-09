using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Grasshopper.Kernel;
using Rhino;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>
    /// A unit of background work for an async component. <see cref="GetData"/> and
    /// <see cref="SetData"/> run on the Grasshopper UI thread; <see cref="DoWork"/> runs
    /// on a background thread and must observe the cancellation token regularly.
    /// </summary>
    public abstract class AeroWorker
    {
        public Exception Error { get; set; }
        public bool Cancelled { get; set; }

        /// <summary>Set by <see cref="GetData"/> when there is nothing worth running.</summary>
        public bool Aborted { get; set; }

        /// <summary>The component this worker belongs to; needed for by-name output access.</summary>
        public AeroComponentBase Parent { get; internal set; }

        /// <summary>
        /// What the capsule should say once the run finishes. Left null it reads "Done",
        /// which tells the user nothing about what they just waited for.
        /// </summary>
        public string StatusMessage { get; set; }

        public readonly List<(GH_RuntimeMessageLevel Level, string Text)> Messages
            = new List<(GH_RuntimeMessageLevel, string)>();

        protected void AddMessage(GH_RuntimeMessageLevel level, string text)
            => Messages.Add((level, text));

        /// <summary>
        /// Surface <see cref="EngineCapabilities.Explain"/> notes without turning permanent
        /// engine traits into a Warning balloon on every solve.
        /// Warnings (case asked for something the engine will drop) raise a balloon.
        /// Info notes go to the report only.
        /// </summary>
        protected void ReportCapabilityNotes(IEnumerable<CapabilityNote> notes, List<string> report = null)
        {
            if (notes == null) return;

            foreach (var note in notes)
            {
                if (note == null || string.IsNullOrWhiteSpace(note.Message))
                    continue;

                report?.Add(note.Message);

                if (note.Severity == CapabilitySeverity.Warning)
                    AddMessage(GH_RuntimeMessageLevel.Warning, note.Message);
            }
        }

        /// <summary>Stop before any background work starts, reporting why.</summary>
        protected void Abort(GH_RuntimeMessageLevel level, string text)
        {
            Aborted = true;
            AddMessage(level, text);
        }

        /// <summary>Stop quietly: a required input simply is not wired yet.</summary>
        protected void AbortAwaitingInput() => Aborted = true;

        /// <summary>Collect inputs from the canvas (UI thread).</summary>
        public abstract void GetData(IGH_DataAccess da, AeroComponentBase parent);

        /// <summary>Heavy work (background thread). Call <paramref name="report"/> for progress.</summary>
        public abstract void DoWork(Action<double, string> report, CancellationToken token);

        /// <summary>Publish outputs to the canvas (UI thread).</summary>
        public abstract void SetData(IGH_DataAccess da);
    }

    /// <summary>
    /// Convenience <see cref="ISolveMonitor"/> that bridges an engine Solve loop to a
    /// worker's progress callback and collects the latest residual snapshot.
    /// </summary>
    public sealed class WorkerSolveMonitor : ISolveMonitor
    {
        private readonly Action<double, string> _report;

        public WorkerSolveMonitor(Action<double, string> report, CancellationToken token)
        {
            _report = report;
            Cancellation = token;
        }

        public CancellationToken Cancellation { get; }
        public Residuals Latest { get; private set; }

        public void Report(double fraction, string status) => _report?.Invoke(fraction, status);
        public void Log(string line) { }
        public void ReportResiduals(Residuals snapshot) => Latest = snapshot;
    }

    /// <summary>
    /// Base for components that run long engine operations off the UI thread while
    /// streaming progress. Subclasses implement <see cref="CreateWorker"/>; the
    /// collapsible-input system is inherited from <see cref="AeroComponentBase"/>.
    /// </summary>
    public abstract class AeroAsyncComponentBase : AeroComponentBase
    {
        private AeroWorker _worker;
        private CancellationTokenSource _cts;
        private Task _task;
        private bool _hasResult;

        protected AeroAsyncComponentBase(string name, string nickname, string description, string subCategory)
            : base(name, nickname, description, subCategory)
        {
        }

        /// <summary>Create a fresh worker for one run.</summary>
        protected abstract AeroWorker CreateWorker();

        protected sealed override void AeroSolveInstance(IGH_DataAccess da)
        {
            // Second pass: the background task finished and re-expired us; deliver results.
            if (_hasResult)
            {
                var worker = _worker;
                _hasResult = false;
                _worker = null;

                if (worker == null) return;

                if (worker.Error != null)
                {
                    var err = AeroDiagnostics.Translate(worker.Error);
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
                    return;
                }

                foreach (var m in worker.Messages)
                    AddRuntimeMessage(m.Level, m.Text);

                if (!worker.Cancelled)
                    worker.SetData(da);
                return;
            }

            // First pass: gather inputs on the UI thread, then start background work.
            CancelRunningTask();

            var w = CreateWorker();
            w.Parent = this;
            w.GetData(da, this);

            // Nothing worth running: the definition is unfinished, or the inputs were
            // rejected outright. Report here rather than launching a solve that would only
            // deliver the same complaint a second later.
            if (w.Aborted || IsAwaitingInput)
            {
                foreach (var m in w.Messages)
                    AddRuntimeMessage(m.Level, m.Text);
                Message = null;
                return;
            }

            _worker = w;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;

            Message = "Running...";

            _task = Task.Run(() =>
            {
                try
                {
                    w.DoWork(ReportProgress, token);
                }
                catch (OperationCanceledException)
                {
                    w.Cancelled = true;
                }
                catch (Exception ex)
                {
                    w.Error = ex;
                }
                finally
                {
                    if (!token.IsCancellationRequested)
                        ScheduleDelivery(w);
                }
            }, token);
        }

        private void ScheduleDelivery(AeroWorker worker)
        {
            RhinoApp.InvokeOnUiThread((Action)(() =>
            {
                if (!ReferenceEquals(worker, _worker)) return; // superseded by a newer run
                _hasResult = true;
                Message = worker.Cancelled ? "Cancelled"
                        : worker.Error != null ? "Error"
                        : string.IsNullOrWhiteSpace(worker.StatusMessage) ? "Done"
                        : worker.StatusMessage;
                ExpireSolution(true);
            }));
        }

        private void ReportProgress(double fraction, string status)
        {
            RhinoApp.InvokeOnUiThread((Action)(() =>
            {
                Message = string.IsNullOrEmpty(status) ? $"{fraction:P0}" : $"{status} {fraction:P0}";
                Grasshopper.Instances.RedrawCanvas();
            }));
        }

        private void CancelRunningTask()
        {
            if (_cts != null)
            {
                try { _cts.Cancel(); } catch { /* ignore */ }
                _cts.Dispose();
                _cts = null;
            }
            _worker = null;
            _hasResult = false;
        }

        public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
        {
            Menu_AppendItem(menu, "Cancel run", (s, e) => CancelRunningTask(), _cts != null);
            Menu_AppendSeparator(menu);
            base.AppendAdditionalMenuItems(menu);
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            CancelRunningTask();
            base.RemovedFromDocument(document);
        }
    }
}
