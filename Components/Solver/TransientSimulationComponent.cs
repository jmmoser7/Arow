using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    /// <summary>
    /// Runs a time-accurate solve and draws it while it runs.
    ///
    /// Lattice-Boltzmann engines such as FluidX3D march in small explicit steps on a
    /// uniform grid, so a snapshot is always available and cheap to export. This
    /// component exploits that: the engine streams frames from its own process, the
    /// viewport picks them up on Rhino's idle tick, and the Grasshopper solution is
    /// left alone until the run ends. Live motion therefore costs no recomputation of
    /// the definition — expiring this component on every frame would re-run the whole
    /// downstream graph several times a second.
    ///
    /// Any engine that implements <see cref="ITransientSolverProvider"/> works here;
    /// FluidX3D is simply the first one that can stream.
    /// </summary>
    public class TransientSimulationComponent : AeroAsyncComponentBase
    {
        private readonly LiveFlowPreview _preview = new LiveFlowPreview();

        // Kept so the outputs survive a pass where the run toggle is off, instead of
        // collapsing to nulls the moment the user stops the solve.
        private CaseHandle _lastCase;
        private FieldResult _lastField;
        private Mesh _lastSection;
        private Residuals _lastResiduals;
        private string _lastStatus;

        public TransientSimulationComponent()
            : base("Transient Simulation", "Transient",
                   "Run a transient wind or ventilation solve and watch the flow develop live " +
                   "in the viewport. Requires an engine that can stream frames (FluidX3D).",
                   AeroCategories.Solver) { }

        internal LiveFlowPreview Preview => _preview;

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Mesh", "M", "Meshed case handle from Auto Mesh (Engine: FluidX3D).",
                            () => new Param_MeshHandle(), InputTier.Primary);
            inputs.AddParam("Boundaries", "BC", "Boundary conditions. One inflow is required.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Duration", "T", "Simulated time to run, in seconds. 0 runs until you switch Solve off.",
                             InputTier.Primary, 0.0);
            inputs.AddBoolean("Solve", "Go", "Start the solve. Switch off to stop it; the last frame stays on screen.",
                              InputTier.Primary, false);

            inputs.AddParam("Solver", "Solver", "Solver configuration. Defaults to the engine the mesh was built for.",
                            () => new Param_SolverConfig(), InputTier.Optional);
            inputs.AddParam("Run", "Run", "Run configuration (GPU device, step limit).",
                            () => new Param_RunConfig(), InputTier.Optional);

            inputs.AddBoolean("Live", "Live", "Stream frames to the viewport. Off runs headless and faster.",
                              InputTier.Optional, true);
            inputs.AddText("Display", "Disp", "Live display: 'slice', 'particles', or 'both'.",
                           InputTier.Optional, "both");
            inputs.AddPlane("Section", "Pl", "Plane for the coloured section. Defaults to pedestrian level.",
                            InputTier.Optional);
            inputs.AddInteger("Particles", "N", "Tracer particles carried by the live flow field.",
                              InputTier.Optional, 2000);
            inputs.AddNumber("Speed Scale", "Max", "Top of the colour ramp in m/s. 0 tracks the peak speed of each frame.",
                             InputTier.Optional, 0.0);
            inputs.AddNumber("Frame Rate", "Hz", "Frames per second the engine should try to export.",
                             InputTier.Optional, 8.0);
            inputs.AddInteger("Preview Cells", "Cells", "Upper bound on samples per streamed frame. Lower is faster.",
                              InputTier.Optional, 250000);
            inputs.AddBoolean("Pressure", "p", "Also export gauge pressure with every frame.",
                              InputTier.Optional, false);
            inputs.AddText("Case Name", "Name", "Optional display name for the case.",
                           InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_CaseHandle(), "Case", "Case",
                                  "Solved case handle.", GH_ParamAccess.item);
            pManager.AddParameter(new Param_FieldResult(), "Field", "U",
                                  "Velocity field of the last frame, ready for the Results and Visualization panels.",
                                  GH_ParamAccess.item);
            pManager.AddMeshParameter("Section", "Sec",
                                      "Coloured section mesh of the last frame.", GH_ParamAccess.item);
            pManager.AddParameter(new Param_Residuals(), "Residuals", "Res",
                                  "Peak-speed history, the stability signal for an explicit scheme.",
                                  GH_ParamAccess.item);
            pManager.AddTextParameter("Status", "S", "Solve status.", GH_ParamAccess.item);
        }

        protected override AeroWorker CreateWorker() => new TransientWorker();

        // ---- live viewport ----------------------------------------------------

        public override bool IsPreviewCapable => true;

        public override BoundingBox ClippingBox
        {
            get
            {
                var box = base.ClippingBox;
                var live = _preview.ClippingBox;
                if (live.IsValid)
                    box.Union(live);
                return box;
            }
        }

        public override void DrawViewportMeshes(IGH_PreviewArgs args)
        {
            base.DrawViewportMeshes(args);
            if (!Hidden && !Locked)
                _preview.DrawMeshes(args);
        }

        public override void DrawViewportWires(IGH_PreviewArgs args)
        {
            base.DrawViewportWires(args);
            if (!Hidden && !Locked)
                _preview.DrawWires(args);
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            _preview.Clear();
            base.RemovedFromDocument(document);
        }

        public override void DocumentContextChanged(GH_Document document, GH_DocumentContext context)
        {
            if (context == GH_DocumentContext.Close || context == GH_DocumentContext.Unloaded)
                _preview.Clear();
            base.DocumentContextChanged(document, context);
        }

        protected override Bitmap Icon => null;
        public override Guid ComponentGuid => new Guid(GuidRegistry.TransientSimulation);
        public override GH_Exposure Exposure => GH_Exposure.primary;

        // ---- worker -----------------------------------------------------------

        private sealed class TransientWorker : AeroWorker
        {
            private TransientSimulationComponent _owner;
            private LiveFlowPreview _preview;
            private object _session;

            private MeshHandle _meshHandle;
            private readonly List<BoundaryCondition> _boundaries = new List<BoundaryCondition>();
            private SolverConfig _solver;
            private RunConfig _run;
            private TransientOptions _options;
            private string _caseName;
            private bool _go;
            private bool _ready;

            private CaseHandle _caseHandle;
            private FieldResult _field;
            private Mesh _section;
            private Residuals _residuals;
            private string _status;

            public override void GetData(IGH_DataAccess da, AeroComponentBase parent)
            {
                var comp = (TransientSimulationComponent)parent;
                _owner = comp;
                _preview = comp.Preview;

                _go = false;
                comp.GetData(da, "Solve", ref _go);

                ConfigurePreview(comp, da);

                if (!_go)
                {
                    // Leave the last frame on screen but stop advecting it, so a stopped
                    // run reads as a still image rather than a flow that never ends.
                    _preview.Stop();
                    return;
                }

                GH_MeshHandle meshGoo = null;
                if (!comp.GetData(da, "Mesh", ref meshGoo) || meshGoo?.Value == null)
                {
                    AddMessage(GH_RuntimeMessageLevel.Error, "Mesh input is required.");
                    return;
                }

                _meshHandle = meshGoo.Value;
                if (string.IsNullOrWhiteSpace(_meshHandle.CaseDirectory))
                {
                    AddMessage(GH_RuntimeMessageLevel.Error, "Mesh handle has no case directory.");
                    return;
                }

                var bcGoos = new List<GH_BoundaryCondition>();
                comp.GetDataList(da, "Boundaries", bcGoos);
                _boundaries.Clear();
                foreach (var goo in bcGoos)
                {
                    if (goo?.Value != null)
                        _boundaries.Add(goo.Value);
                }

                if (_boundaries.Count == 0)
                {
                    AddMessage(GH_RuntimeMessageLevel.Error,
                        "At least one boundary condition is required. Connect an ABL Inflow or Uniform Inflow.");
                    return;
                }

                GH_SolverConfig solverGoo = null;
                _solver = comp.GetData(da, "Solver", ref solverGoo) && solverGoo?.Value != null
                    ? solverGoo.Value.Duplicate()
                    : new SolverConfig { Engine = _meshHandle.Engine };

                // This component is the transient entry point, so the study is implied
                // even when the solver config came from a shared Solver Settings node.
                _solver.Study = _solver.Study == StudyType.NaturalVentilation
                    ? StudyType.NaturalVentilation
                    : StudyType.TransientWind;

                GH_RunConfig runGoo = null;
                _run = comp.GetData(da, "Run", ref runGoo) && runGoo?.Value != null
                    ? runGoo.Value.Duplicate()
                    : new RunConfig();

                var duration = SolverHelpers.ReadOptionalNumber(comp, da, "Duration", 0.0);
                _run.EndTime = duration > 0 ? duration : (double?)null;

                _options = ReadOptions(comp, da);

                // The engine reads its live settings out of the case file, so they have to
                // ride along with the solver config that WriteCase sees.
                _solver.Advanced = MergeAdvanced(_solver.Advanced, _options);

                _caseName = SolverHelpers.ReadOptionalText(comp, da, "Case Name", null);

                if (_options.LivePreview)
                    _session = _preview.Start();
                else
                    _preview.Clear();

                _ready = true;
            }

            private void ConfigurePreview(TransientSimulationComponent comp, IGH_DataAccess da)
            {
                _preview.Enabled = ReadOptionalBoolean(comp, da, "Live", true);
                _preview.Mode = ParseDisplayMode(SolverHelpers.ReadOptionalText(comp, da, "Display", "both"));
                _preview.ParticleCount = Math.Max(0, SolverHelpers.ReadOptionalInteger(comp, da, "Particles", 2000));
                _preview.SpeedScale = Math.Max(0.0, SolverHelpers.ReadOptionalNumber(comp, da, "Speed Scale", 0.0));

                var plane = Plane.Unset;
                _preview.SlicePlane = comp.InputHasData("Section") && comp.GetData(da, "Section", ref plane) && plane.IsValid
                    ? plane
                    : (Plane?)null;
            }

            private TransientOptions ReadOptions(TransientSimulationComponent comp, IGH_DataAccess da)
                => new TransientOptions
                {
                    LivePreview = ReadOptionalBoolean(comp, da, "Live", true),
                    TargetFrameRateHz = Math.Max(0.5, SolverHelpers.ReadOptionalNumber(comp, da, "Frame Rate", 8.0)),
                    MaxPreviewCells = Math.Max(1000, SolverHelpers.ReadOptionalInteger(comp, da, "Preview Cells", 250_000)),
                    ExportPressure = ReadOptionalBoolean(comp, da, "Pressure", false),
                    IncludeSolidMask = true,
                };

            private static bool ReadOptionalBoolean(AeroComponentBase comp, IGH_DataAccess da, string name, bool fallback)
            {
                var value = fallback;
                if (comp.InputHasData(name))
                    comp.GetData(da, name, ref value);
                return value;
            }

            private static LiveFlowPreview.DisplayMode ParseDisplayMode(string text)
            {
                switch ((text ?? string.Empty).Trim().ToLowerInvariant())
                {
                    case "slice":
                    case "section":
                        return LiveFlowPreview.DisplayMode.Slice;
                    case "particles":
                    case "particle":
                    case "tracers":
                        return LiveFlowPreview.DisplayMode.Particles;
                    default:
                        return LiveFlowPreview.DisplayMode.Both;
                }
            }

            private static AeroSettings MergeAdvanced(AeroSettings existing, TransientOptions options)
            {
                var settings = existing?.Duplicate() ?? new AeroSettings("fluidx3d");
                settings.Set("livePreview", options.LivePreview)
                        .Set("frameRateHz", options.TargetFrameRateHz)
                        .Set("maxPreviewCells", options.MaxPreviewCells)
                        .Set("exportPressure", options.ExportPressure);
                return settings;
            }

            public override void DoWork(Action<double, string> report, CancellationToken token)
            {
                if (!_go)
                {
                    _status = "Idle. Set Solve to true to start.";
                    return;
                }

                if (!_ready)
                    return;

                try
                {
                    Run(report, token);
                }
                finally
                {
                    // Only our own session: a cancelled run keeps going until its engine
                    // process exits, by which time a newer run may already be drawing.
                    if (_session != null)
                        _preview.Stop(_session);
                }
            }

            private void Run(Action<double, string> report, CancellationToken token)
            {
                string detail = null;
                var provider = SolverRegistry.Get(_solver.Engine);
                if (provider == null || !provider.IsAvailable(out detail))
                {
                    AddMessage(GH_RuntimeMessageLevel.Warning,
                        "Engine not available: " + (detail ?? $"No provider registered for {_solver.Engine}."));
                    return;
                }

                if (!(provider is ITransientSolverProvider transient))
                {
                    AddMessage(GH_RuntimeMessageLevel.Error,
                        $"{provider.DisplayName} cannot run a streamed transient solve. " +
                        "Set the solver engine to FluidX3D, or use Wind Simulation for a steady run.");
                    return;
                }

                if (_options.LivePreview && !transient.SupportsLivePreview)
                {
                    AddMessage(GH_RuntimeMessageLevel.Remark,
                        $"{provider.DisplayName} runs transiently but cannot stream frames; " +
                        "the run continues without a live view.");
                    _options.LivePreview = false;
                    _preview.Clear();
                }

                var caseDirectory = _meshHandle.CaseDirectory;
                var projectDirectory = Path.GetDirectoryName(caseDirectory);
                var name = Path.GetFileName(caseDirectory);
                if (string.IsNullOrWhiteSpace(projectDirectory) || string.IsNullOrWhiteSpace(name))
                {
                    AddMessage(GH_RuntimeMessageLevel.Error,
                        "Could not resolve the project directory from the mesh case path.");
                    return;
                }

                var setup = new CaseSetup
                {
                    ProjectDirectory = projectDirectory,
                    Name = name,
                    Solver = _solver,
                    Run = _run,
                };
                setup.BoundaryConditions.AddRange(_boundaries);

                var monitor = new WorkerSolveMonitor(report, token);

                report(0.05, "Writing case");
                token.ThrowIfCancellationRequested();

                _caseHandle = provider.WriteCase(setup, monitor);
                if (_caseHandle == null)
                {
                    AddMessage(GH_RuntimeMessageLevel.Warning, "WriteCase did not return a case handle.");
                    return;
                }

                report(0.1, "Starting engine");
                transient.SolveTransient(_caseHandle, _solver, _run, _options, _preview, monitor, token);

                if (!string.IsNullOrWhiteSpace(_caseName))
                    _caseHandle.Name = _caseName;

                _residuals = monitor.Latest;
                _status = _residuals?.Message ?? "Transient run finished.";

                // Publish what the user was just looking at, so the outputs and the
                // viewport agree without re-reading the case from disk.
                var frame = _preview.LatestFrame;
                if (frame != null && frame.HasData)
                {
                    _field = frame.ToFieldResult("U");
                    _field.Source = _caseHandle;
                }

                _section = _preview.SliceMesh;
                report(1.0, "Done");
            }

            public override void SetData(IGH_DataAccess da)
            {
                var owner = _owner;
                if (owner == null)
                    return;

                if (_caseHandle != null) owner._lastCase = _caseHandle;
                if (_field != null) owner._lastField = _field;
                if (_section != null) owner._lastSection = _section;
                if (_residuals != null) owner._lastResiduals = _residuals;
                if (!string.IsNullOrEmpty(_status)) owner._lastStatus = _status;

                if (owner._lastCase != null) da.SetData(0, new GH_CaseHandle(owner._lastCase));
                if (owner._lastField != null) da.SetData(1, new GH_FieldResult(owner._lastField));
                if (owner._lastSection != null) da.SetData(2, owner._lastSection);
                if (owner._lastResiduals != null) da.SetData(3, new GH_Residuals(owner._lastResiduals));

                da.SetData(4, owner._lastStatus ?? "Idle.");
            }
        }
    }
}
