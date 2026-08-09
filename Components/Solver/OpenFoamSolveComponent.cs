using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class OpenFoamSolveComponent : AeroAsyncComponentBase
    {
        public OpenFoamSolveComponent()
            : base("OpenFOAM Solve", "OFSolve",
                   "Run an OpenFOAM finite-volume solve on a meshed case.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Mesh", "M", "Meshed case handle from Auto Mesh.",
                            () => new Param_MeshHandle(), InputTier.Primary);
            inputs.AddParam("Boundaries", "BC", "Boundary conditions to apply.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
            inputs.AddText("Turbulence", "Tu",
                           "kOmegaSST, kEpsilon, realizableKEpsilon, laminar or LES. " +
                           "realizableKEpsilon currently writes a plain kEpsilon dictionary; " +
                           "LES falls back to k-omega SST.",
                           InputTier.Primary, "kOmegaSST");
            inputs.AddInteger("Iterations", "It",
                              "Maximum SIMPLE iterations. The run stops earlier if every residual " +
                              "reaches the convergence criterion, so raising this costs nothing on a " +
                              "case that converges. Default 1000.",
                              InputTier.Primary, 1000);
            inputs.AddNumber("Convergence", "Cv",
                             "Residual level counted as converged, and the level the run stops at. " +
                             "1e-3 is a quick look, 1e-4 the default, 1e-5 a careful run.",
                             InputTier.Primary, 1e-4);
            inputs.AddInteger("Cores", "C",
                              "CPU cores. Above 1 the case is decomposed and run under MPI, then " +
                              $"reconstructed. This machine has {Environment.ProcessorCount}. " +
                              "Falls back to a single core if no MPI launcher is installed.",
                              InputTier.Primary, 4);
            inputs.AddText("Scheme", "Sc",
                           "robust, balanced or accurate. Robust uses upwind differencing and heavy " +
                           "under-relaxation: it converges on a poor mesh but smears the wake. " +
                           "Accurate is second order and needs a good mesh.",
                           InputTier.Optional, "balanced");
            inputs.AddText("Study", "St",
                           "wind (steady SIMPLE), transient (PIMPLE), buoyancy or ventilation " +
                           "(Boussinesq). Buoyancy adds a temperature field and needs thermal boundaries.",
                           InputTier.Optional, "wind");
            inputs.AddNumber("Kinematic Viscosity", "Nu",
                             "Kinematic viscosity in m^2/s. Air at 20 C is 1.5e-5. Changing it " +
                             "changes the Reynolds number.",
                             InputTier.Optional, 1.5e-5);
            inputs.AddInteger("Write Interval", "Wi",
                              "Iterations between written time directories. A small value fills " +
                              "the disk on a long run.",
                              InputTier.Optional, 100);
            inputs.AddText("Case Name", "Name", "Optional display name for the case.",
                           InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Case", "Case", "Solved case handle.", () => new Param_CaseHandle());
            outputs.AddParam("Residuals", "Res", "Convergence residual history.",
                             () => new Param_Residuals(), InputTier.Optional);
            outputs.AddText("Status", "S", "Solve status summary.", InputTier.Optional);
        }

        protected override AeroWorker CreateWorker() => new OpenFoamSolveWorker();

        protected override string IconName => "Wind";

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.OpenFoamSolve);
        public override GH_Exposure Exposure => GH_Exposure.primary;

        private sealed class OpenFoamSolveWorker : AeroWorker
        {
            private MeshHandle _meshHandle;
            private readonly List<BoundaryCondition> _boundaries = new List<BoundaryCondition>();
            private SolverConfig _solver;
            private RunConfig _run;
            private string _caseName;

            private CaseHandle _caseHandle;
            private Residuals _residuals;
            private string _status;

            public override void GetData(IGH_DataAccess da, AeroComponentBase parent)
            {
                var comp = (OpenFoamSolveComponent)parent;

                var haveMesh = comp.RequireInput("Mesh");
                var haveBoundaries = comp.RequireInput("Boundaries");
                if (!haveMesh || !haveBoundaries)
                {
                    AbortAwaitingInput();
                    return;
                }

                GH_MeshHandle meshGoo = null;
                if (!comp.GetData(da, "Mesh", ref meshGoo) || meshGoo?.Value == null)
                {
                    Abort(GH_RuntimeMessageLevel.Error,
                          "Mesh could not be read. Connect the Mesh output of Auto Mesh.");
                    return;
                }

                _meshHandle = meshGoo.Value;

                if (string.IsNullOrWhiteSpace(_meshHandle.CaseDirectory))
                {
                    Abort(GH_RuntimeMessageLevel.Error,
                          "The mesh handle has no case directory, so Auto Mesh did not finish. " +
                          "Check its Report output.");
                    return;
                }

                if (_meshHandle.Engine != SolverEngine.OpenFoam)
                {
                    Abort(GH_RuntimeMessageLevel.Error,
                          "This mesh was built by " + _meshHandle.Engine +
                          ". Connect an OpenFOAM Mesh component, or use the FluidX3D Simulation component instead.");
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

                BuildFromDirectInputs(comp, da);

                _caseName = SolverHelpers.ReadOptionalText(comp, da, "Case Name", null);
            }

            private void BuildFromDirectInputs(OpenFoamSolveComponent comp, IGH_DataAccess da)
            {
                _solver = new SolverConfig { Engine = SolverEngine.OpenFoam };
                _run = new RunConfig();

                var iterations = 0;
                if (comp.GetData(da, "Iterations", ref iterations) && iterations > 0)
                    _run.MaxIterations = iterations;

                var convergence = 0.0;
                if (comp.GetData(da, "Convergence", ref convergence) && convergence > 0)
                    _run.ConvergenceCriterion = convergence;

                var writeInterval = 0;
                if (comp.GetData(da, "Write Interval", ref writeInterval) && writeInterval > 0)
                    _run.WriteInterval = writeInterval;

                var cores = 0;
                if (comp.GetData(da, "Cores", ref cores) && cores > 0)
                {
                    if (cores > Environment.ProcessorCount)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Warning,
                            $"Asked for {cores} cores but this machine has {Environment.ProcessorCount}. " +
                            "Oversubscribing MPI makes a solve slower, so it will be capped.");
                    }
                    _run.Cores = cores;
                }

                var scheme = SolverHelpers.ReadOptionalText(comp, da, "Scheme", null);
                if (!string.IsNullOrWhiteSpace(scheme))
                    _solver.SchemePreset = SolverHelpers.NormalizeSchemePreset(scheme);

                var turbulence = SolverHelpers.ReadOptionalText(comp, da, "Turbulence", null);
                if (!string.IsNullOrWhiteSpace(turbulence))
                    _solver.Turbulence = SolverHelpers.ParseTurbulenceModel(turbulence);

                var nu = 0.0;
                if (comp.GetData(da, "Kinematic Viscosity", ref nu) && nu > 0)
                    _solver.KinematicViscosity = nu;

                var study = SolverHelpers.ReadOptionalText(comp, da, "Study", null);
                if (!string.IsNullOrWhiteSpace(study))
                    _solver.Study = SolverHelpers.ParseStudyType(study);
            }

            public override void DoWork(Action<double, string> report, CancellationToken token)
            {
                if (_meshHandle == null || _boundaries.Count == 0 || _solver == null || _run == null)
                    return;

                string detail = null;
                var provider = SolverRegistry.Get(_solver.Engine);
                if (provider == null || !provider.IsAvailable(out detail))
                {
                    AddMessage(GH_RuntimeMessageLevel.Warning,
                        "Engine not available: " + (detail ?? "No provider registered for " + _solver.Engine + "."));
                    return;
                }

                var caseDir = _meshHandle.CaseDirectory;
                var projectDir = Path.GetDirectoryName(caseDir);
                var name = Path.GetFileName(caseDir);

                if (string.IsNullOrWhiteSpace(projectDir) || string.IsNullOrWhiteSpace(name))
                {
                    AddMessage(GH_RuntimeMessageLevel.Error,
                        "Could not resolve project directory from mesh case path.");
                    return;
                }

                var setup = new CaseSetup
                {
                    ProjectDirectory = projectDir,
                    Name = name,
                    Domain = _meshHandle.Domain,
                    Solver = _solver,
                    Run = _run,
                };
                setup.BoundaryConditions.AddRange(_boundaries);

                ReportCapabilityGaps(provider, setup);

                var monitor = new WorkerSolveMonitor(report, token);

                try
                {
                    report(0.05, "Writing case");
                    token.ThrowIfCancellationRequested();

                    _caseHandle = provider.WriteCase(setup, monitor);
                    if (_caseHandle == null)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Warning, "WriteCase did not return a case handle.");
                        return;
                    }

                    report(0.15, "Solving");
                    provider.Solve(_caseHandle, _solver, _run, monitor, token);

                    _residuals = monitor.Latest;

                    if (!string.IsNullOrWhiteSpace(_caseName))
                        _caseHandle.Name = _caseName;

                    _status = BuildStatus(_residuals);
                    StatusMessage = BuildCapsuleMessage(_residuals);
                    report(1.0, "Done");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var err = AeroDiagnostics.Translate(ex, _solver.Engine);
                    AddMessage(GH_RuntimeMessageLevel.Error, err.ToString());
                    _status = "Solve failed: " + err.Summary;
                }
            }

            /// <summary>
            /// Say what the chosen engine cannot represent about this case before it runs.
            /// A backend with no aerodynamic roughness, or one that reaches "steady" by
            /// averaging a transient, still returns confident-looking numbers, so the gap
            /// has to be stated where the run is launched rather than inferred later.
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
                }
            }

            private static string BuildStatus(Residuals residuals)
            {
                if (residuals == null)
                    return "Solve finished (no residual data).";

                if (!string.IsNullOrWhiteSpace(residuals.Message))
                    return residuals.Message;

                var worst = residuals.WorstLatest();
                if (worst.HasValue)
                    return $"Solve finished ({residuals.Verdict}, worst residual {worst.Value:0.2e}).";

                return $"Solve finished ({residuals.Verdict}).";
            }

            /// <summary>
            /// The verdict and the iteration count belong on the capsule. "Done" after a
            /// four-minute wait says nothing about whether the answer is usable.
            /// </summary>
            private static string BuildCapsuleMessage(Residuals residuals)
            {
                if (residuals == null)
                    return "Done";

                var worst = residuals.WorstLatest();
                return worst.HasValue
                    ? $"{residuals.Verdict} @ {residuals.Iterations} it, {worst.Value:0.0e0}"
                    : residuals.Verdict.ToString();
            }

            public override void SetData(IGH_DataAccess da)
            {
                if (_caseHandle == null)
                    return;

                var comp = (OpenFoamSolveComponent)Parent;
                comp.SetData(da, "Case", new GH_CaseHandle(_caseHandle));

                if (_residuals != null)
                    comp.SetData(da, "Residuals", new GH_Residuals(_residuals));

                comp.SetData(da, "Status", _status ?? "Done");
            }
        }
    }
}
