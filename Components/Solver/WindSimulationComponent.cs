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
    public class WindSimulationComponent : AeroAsyncComponentBase
    {
        public WindSimulationComponent()
            : base("Wind Simulation", "Wind",
                   "Run a steady wind CFD solve on a meshed case.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Mesh", "M", "Meshed case handle from Auto Mesh.",
                            () => new Param_MeshHandle(), InputTier.Primary);
            inputs.AddParam("Boundaries", "BC", "Boundary conditions to apply.",
                            () => new Param_BoundaryCondition(), InputTier.Primary, GH_ParamAccess.list);
            inputs.AddParam("Solver", "Solver", "Solver configuration.",
                            () => new Param_SolverConfig(), InputTier.Optional);
            inputs.AddParam("Run", "Run", "Run configuration.",
                            () => new Param_RunConfig(), InputTier.Optional);
            inputs.AddText("Case Name", "Name", "Optional display name for the case.",
                           InputTier.Optional);
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_CaseHandle(), "Case", "Case",
                                  "Solved case handle.", GH_ParamAccess.item);
            pManager.AddParameter(new Param_Residuals(), "Residuals", "Res",
                                  "Convergence residual history.", GH_ParamAccess.item);
            pManager.AddTextParameter("Status", "S", "Solve status summary.", GH_ParamAccess.item);
        }

        protected override AeroWorker CreateWorker() => new WindWorker();

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindSimulation);
        public override GH_Exposure Exposure => GH_Exposure.primary;

        private sealed class WindWorker : AeroWorker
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
                var comp = (WindSimulationComponent)parent;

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
                if (!comp.GetDataList(da, "Boundaries", bcGoos) || bcGoos.Count == 0)
                {
                    AddMessage(GH_RuntimeMessageLevel.Error, "At least one boundary condition is required.");
                    return;
                }

                _boundaries.Clear();
                foreach (var bcGoo in bcGoos)
                {
                    if (bcGoo?.Value != null)
                        _boundaries.Add(bcGoo.Value);
                }

                if (_boundaries.Count == 0)
                {
                    AddMessage(GH_RuntimeMessageLevel.Error, "Boundary inputs are empty.");
                    return;
                }

                GH_SolverConfig solverGoo = null;
                if (comp.GetData(da, "Solver", ref solverGoo) && solverGoo?.Value != null)
                    _solver = solverGoo.Value.Duplicate();
                else
                    _solver = new SolverConfig { Engine = _meshHandle.Engine };

                GH_RunConfig runGoo = null;
                if (comp.GetData(da, "Run", ref runGoo) && runGoo?.Value != null)
                    _run = runGoo.Value.Duplicate();
                else
                    _run = new RunConfig();

                _caseName = SolverHelpers.ReadOptionalText(comp, da, "Case Name", null);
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
                    Domain = null,
                    Solver = _solver,
                    Run = _run,
                };
                setup.BoundaryConditions.AddRange(_boundaries);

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
                    report(1.0, "Done");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var err = AeroDiagnostics.Translate(ex, _solver.Engine);
                    AddMessage(GH_RuntimeMessageLevel.Warning, err.ToString());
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

            public override void SetData(IGH_DataAccess da)
            {
                if (_caseHandle == null)
                    return;

                da.SetData(0, new GH_CaseHandle(_caseHandle));

                if (_residuals != null)
                    da.SetData(1, new GH_Residuals(_residuals));

                da.SetData(2, _status ?? "Done");
            }
        }
    }
}
