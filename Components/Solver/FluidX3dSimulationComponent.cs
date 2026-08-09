using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Grasshopper.Kernel;
using AeroGH.Components.Meshing;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class FluidX3dSimulationComponent : AeroAsyncComponentBase
    {
        public FluidX3dSimulationComponent()
            : base("FluidX3D Simulation", "FX3D",
                   "Voxelize, compile and run a FluidX3D lattice-Boltzmann wind simulation on the GPU.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Domain", "D", "CFD domain for the lattice.",
                            () => new Param_AeroDomain(), InputTier.Primary);
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to voxelize.",
                               InputTier.Primary, GH_ParamAccess.list);
            inputs.AddParam("Boundaries", "BC",
                            "Inflow, outlet and wall conditions. FluidX3D has only no-slip bounce-back " +
                            "walls, so roughness length and wall functions on the connected boundaries " +
                            "are ignored.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
            inputs.AddInteger("Cells Across Building", "N",
                              "Cells spanning the narrowest building. On a uniform lattice there is no " +
                              "local refinement, so this sets resolution everywhere and cost scales with " +
                              "the fourth power (three in space, one in time).",
                              InputTier.Primary);
            inputs.AddNumber("Physical Duration", "T",
                             "Seconds of simulated time. The steady answer is a time average over the " +
                             "window after washout, not a converged state.",
                             InputTier.Primary, 60.0);
            inputs.AddNumber("Memory Budget", "GB",
                             "GPU memory ceiling in GB. The lattice is capped to fit and the component " +
                             "reports the resolution it actually got.",
                             InputTier.Primary, 4.0);
            inputs.AddNumber("Target Cell Size", "S",
                             "Background cell size in model units. Overrides Cells Across Building. " +
                             "Halving it multiplies the cell count by eight.",
                             InputTier.Optional);
            inputs.AddNumber("Washout Fraction", "W",
                             "Fraction of the run discarded before averaging begins, so the initial " +
                             "transient does not pollute the mean.",
                             InputTier.Optional, 0.5);
            inputs.AddNumber("Lattice Velocity", "uL",
                             "LBM velocity scale. Above roughly 0.1 the scheme loses accuracy and can " +
                             "go unstable; below about 0.02 the run gets needlessly long.",
                             InputTier.Optional, 0.05);
            inputs.AddInteger("GPU Device", "GPU",
                              "OpenCL device index.",
                              InputTier.Optional, 0);
            inputs.AddNumber("Kinematic Viscosity", "Nu",
                             "Kinematic viscosity in m2/s. Air at 20 C is 1.5e-5.",
                             InputTier.Optional, 1.5e-5);
            inputs.AddText("Project Directory", "P", "Root folder for case directories.",
                           InputTier.Optional);
            inputs.AddText("Case Name", "Name", "Optional display name for the case.",
                           InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Case", "Case", "Solved case handle.", () => new Param_CaseHandle());
            outputs.AddInteger("Cell Count", "N", "Total lattice cell count.", InputTier.Optional);
            outputs.AddText("Report", "R", "Setup, compile and solve log.",
                            InputTier.Optional, GH_ParamAccess.list);
            outputs.AddText("Status", "S", "Solve status summary.", InputTier.Optional);
        }

        protected override AeroWorker CreateWorker() => new FluidX3dSimulationWorker();

        protected override string IconName => "Transient";

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.FluidX3dSimulation);
        public override GH_Exposure Exposure => GH_Exposure.primary;

        private sealed class FluidX3dSimulationWorker : AeroWorker
        {
            private AeroDomain _domain;
            private readonly List<Rhino.Geometry.GeometryBase> _geometry = new List<Rhino.Geometry.GeometryBase>();
            private readonly List<BoundaryCondition> _boundaries = new List<BoundaryCondition>();
            private int? _cellsAcross;
            private double _duration = 60.0;
            private double _memoryBudgetGb = 4.0;
            private double _cellSize;
            private double _washout = 0.5;
            private double _latticeVelocity = 0.05;
            private int _gpuDevice;
            private double _viscosity = 1.5e-5;
            private string _projectDirectory;
            private string _caseName;

            private CaseHandle _caseHandle;
            private MeshHandle _meshHandle;
            private long _cellCount;
            private double _resolvedCellSize;
            private readonly List<string> _report = new List<string>();
            private string _status;

            public override void GetData(IGH_DataAccess da, AeroComponentBase parent)
            {
                var comp = (FluidX3dSimulationComponent)parent;

                var haveDomain = comp.RequireInput("Domain");
                var haveGeometry = comp.RequireInput("Geometry");
                var haveBoundaries = comp.RequireInput("Boundaries");
                if (!haveDomain || !haveGeometry || !haveBoundaries)
                {
                    AbortAwaitingInput();
                    return;
                }

                GH_AeroDomain domGoo = null;
                if (!comp.GetData(da, "Domain", ref domGoo) || domGoo?.Value == null)
                {
                    Abort(GH_RuntimeMessageLevel.Error,
                          "Domain could not be read. Connect a Wind Domain component.");
                    return;
                }

                _domain = domGoo.Value;

                if (!MeshingHelpers.TryCollectGeometry(da, comp, "Geometry", _geometry))
                {
                    Abort(GH_RuntimeMessageLevel.Error,
                          "Geometry contained no meshable Breps or Meshes.");
                    return;
                }

                var bcGoos = new List<GH_BoundaryCondition>();
                comp.GetDataList(da, "Boundaries", bcGoos);

                _boundaries.Clear();
                foreach (var bcGoo in bcGoos)
                {
                    if (bcGoo?.Value != null)
                        _boundaries.Add(bcGoo.Value);
                }

                if (_boundaries.Count == 0)
                {
                    Abort(GH_RuntimeMessageLevel.Error,
                          "No usable boundary conditions. Connect at least an inflow component " +
                          "(Uniform Inflow or ABL Inflow).");
                    return;
                }

                var cellsAcross = 0;
                if (comp.GetData(da, "Cells Across Building", ref cellsAcross) && cellsAcross > 0)
                    _cellsAcross = cellsAcross;

                comp.GetData(da, "Physical Duration", ref _duration);
                comp.GetData(da, "Memory Budget", ref _memoryBudgetGb);

                _cellSize = MeshingHelpers.ReadOptionalNumber(comp, da, "Target Cell Size", 0.0);

                _washout = 0.5;
                comp.GetData(da, "Washout Fraction", ref _washout);

                _latticeVelocity = 0.05;
                comp.GetData(da, "Lattice Velocity", ref _latticeVelocity);

                _gpuDevice = 0;
                comp.GetData(da, "GPU Device", ref _gpuDevice);

                _viscosity = 1.5e-5;
                comp.GetData(da, "Kinematic Viscosity", ref _viscosity);

                _projectDirectory = MeshingHelpers.ReadOptionalText(
                    comp, da, "Project Directory", Path.Combine(Path.GetTempPath(), "AeroGH"));

                _caseName = MeshingHelpers.ReadOptionalText(comp, da, "Case Name", null);
            }

            public override void DoWork(Action<double, string> report, CancellationToken token)
            {
                if (_domain == null || _geometry.Count == 0 || _boundaries.Count == 0)
                    return;

                string detail = null;
                var provider = SolverRegistry.Get(SolverEngine.FluidX3D);
                if (provider == null || !provider.IsAvailable(out detail))
                {
                    AddMessage(GH_RuntimeMessageLevel.Warning,
                        $"Engine not available: {detail ?? "No provider registered for " + SolverEngine.FluidX3D + "."}");
                    return;
                }

                var spec = new MeshSpec
                {
                    Domain = _domain,
                    BaseCellSize = _cellSize,
                    QualityPreset = "balanced",
                    CellsAcrossBuilding = _cellsAcross,
                };
                spec.Geometry.AddRange(_geometry);

                var solver = new SolverConfig
                {
                    Engine = SolverEngine.FluidX3D,
                    Study = StudyType.SteadyWind,
                    KinematicViscosity = _viscosity,
                };

                var run = new RunConfig
                {
                    EndTime = _duration,
                    WashoutFraction = _washout,
                    TargetLatticeVelocity = _latticeVelocity,
                    GpuDevice = _gpuDevice,
                };

                var bag = new AeroSettings(SettingsSchema.FluidX3d);
                bag.Set(SettingsSchema.MemoryBudgetGb, _memoryBudgetGb);
                bag.Set(SettingsSchema.DeviceIndex, _gpuDevice);
                solver.Advanced = bag;

                var setup = new CaseSetup
                {
                    ProjectDirectory = _projectDirectory,
                    Name = string.IsNullOrWhiteSpace(_caseName) ? "fluidx3d" : _caseName,
                    Domain = _domain,
                    Mesh = spec,
                    Solver = solver,
                    Run = run,
                };
                setup.BoundaryConditions.AddRange(_boundaries);

                ReportCapabilityGaps(provider, setup);

                _resolvedCellSize = spec.ResolveBaseCellSize();
                var cells = spec.EstimateBackgroundCells();
                _report.Add($"Background lattice: {cells:N0} cells at {_resolvedCellSize:0.###} model units.");
                report(0.02, Compact(cells) + " lattice cells");

                var sink = new WorkerProgressSink(report, _report);

                try
                {
                    report(0.05, "Writing case");
                    _caseHandle = provider.WriteCase(setup, sink);
                    if (_caseHandle == null)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Error, "WriteCase did not return a case handle.");
                        return;
                    }
                    token.ThrowIfCancellationRequested();

                    report(0.15, "Compiling");
                    _meshHandle = provider.Mesh(_caseHandle, spec, sink, token);
                    if (_meshHandle == null)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Error, "Compiling did not return a mesh handle.");
                        return;
                    }
                    token.ThrowIfCancellationRequested();

                    report(0.35, "Solving");
                    var monitor = new WorkerSolveMonitor(report, token);
                    provider.Solve(_caseHandle, solver, run, monitor, token);

                    if (_meshHandle.Report.Count > 0)
                        _report.AddRange(_meshHandle.Report);

                    _cellCount = _meshHandle.CellCount;

                    StatusMessage = Compact(_cellCount) + " cells";
                    _status = "Result is a time average over the post-washout window, not a converged steady state.";
                    report(1.0, "Done");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var err = AeroDiagnostics.Translate(ex, SolverEngine.FluidX3D);
                    AddMessage(GH_RuntimeMessageLevel.Error, err.ToString());
                }

                if (!string.IsNullOrWhiteSpace(_caseName) && _caseHandle != null)
                    _caseHandle.Name = _caseName;
            }

            public override void SetData(IGH_DataAccess da)
            {
                if (_caseHandle == null)
                    return;

                var comp = (FluidX3dSimulationComponent)Parent;
                comp.SetData(da, "Case", new GH_CaseHandle(_caseHandle));
                comp.SetData(da, "Cell Count", _cellCount);
                comp.SetDataList(da, "Report", _report);
                comp.SetData(da, "Status", _status ?? "Done");
            }

            /// <summary>
            /// Say what the chosen engine will not do with this case before it does it.
            /// Refinement regions that a uniform-grid engine ignores change the answer, and
            /// finding that out from the numbers afterwards is much harder than reading it here.
            /// </summary>
            private void ReportCapabilityGaps(ISolverProvider provider, CaseSetup setup)
            {
                var capabilities = provider?.Capabilities;
                if (capabilities == null) return;

                foreach (var note in capabilities.Explain(setup.ToIntent()))
                {
                    AddMessage(
                        note.Severity == CapabilitySeverity.Warning
                            ? GH_RuntimeMessageLevel.Warning
                            : GH_RuntimeMessageLevel.Remark,
                        note.Message);
                    _report.Add(note.Message);
                }
            }

            /// <summary>Cell counts read better as 2.3M than as 2,301,884 on a capsule.</summary>
            private static string Compact(long n)
                => n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M"
                 : n >= 1_000 ? $"{n / 1_000.0:0.#}k"
                 : n.ToString();
        }

        private sealed class WorkerProgressSink : IProgressSink
        {
            private readonly Action<double, string> _report;
            private readonly List<string> _log;

            public WorkerProgressSink(Action<double, string> report, List<string> log)
            {
                _report = report;
                _log = log;
            }

            public void Report(double fraction, string status) => _report?.Invoke(fraction, status);

            public void Log(string line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    _log.Add(line.TrimEnd());
            }
        }
    }
}
