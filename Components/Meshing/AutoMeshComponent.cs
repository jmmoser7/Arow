using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Meshing
{
    public class AutoMeshComponent : AeroAsyncComponentBase
    {
        public AutoMeshComponent()
            : base("Auto Mesh", "AutoMesh",
                   "Generate a CFD mesh from domain geometry via the selected engine.",
                   AeroCategories.Meshing) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Domain", "D", "CFD domain to mesh.",
                            () => new Param_AeroDomain(), InputTier.Primary);
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to mesh around.",
                               InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Target Cell Size", "S", "Background cell size in model units (0 = derive from preset).",
                             InputTier.Optional);
            inputs.AddText("Quality Preset", "Q", "Mesh quality preset: draft, balanced, or fine.",
                           InputTier.Optional, "balanced");
            inputs.AddGeneric("Refinements", "R", "Local refinement regions (from Refinement Region).",
                              InputTier.Optional, GH_ParamAccess.list);
            inputs.AddText("Project Directory", "P", "Root folder for case directories.",
                           InputTier.Optional);
            inputs.AddText("Engine", "E", "CFD engine name (e.g. OpenFOAM).",
                           InputTier.Optional, "OpenFOAM");
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_MeshHandle(), "Mesh", "M", "Generated mesh handle.", GH_ParamAccess.item);
            pManager.AddIntegerParameter("Cell Count", "N", "Total cell count.", GH_ParamAccess.item);
            pManager.AddTextParameter("Report", "R", "Meshing log and checkMesh-style metrics.", GH_ParamAccess.list);
        }

        protected override AeroWorker CreateWorker() => new AutoMeshWorker();

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.AutoMesh);
        public override GH_Exposure Exposure => GH_Exposure.primary;

        private sealed class AutoMeshWorker : AeroWorker
        {
            private AeroDomain _domain;
            private readonly List<Rhino.Geometry.GeometryBase> _geometry = new List<Rhino.Geometry.GeometryBase>();
            private readonly List<RefinementRegion> _refinements = new List<RefinementRegion>();
            private double _cellSize;
            private string _qualityPreset = "balanced";
            private string _projectDirectory;
            private SolverEngine _engine = SolverEngine.OpenFoam;

            private MeshHandle _meshHandle;
            private readonly List<string> _report = new List<string>();

            public override void GetData(IGH_DataAccess da, AeroComponentBase parent)
            {
                var comp = (AutoMeshComponent)parent;

                GH_AeroDomain domGoo = null;
                if (!comp.GetData(da, "Domain", ref domGoo) || domGoo?.Value == null)
                {
                    AddMessage(GH_RuntimeMessageLevel.Error, "Domain input is required.");
                    return;
                }

                _domain = domGoo.Value;

                if (!MeshingHelpers.TryCollectGeometry(da, comp, "Geometry", _geometry))
                {
                    AddMessage(GH_RuntimeMessageLevel.Error, "Geometry input is empty or invalid.");
                    return;
                }

                _cellSize = MeshingHelpers.ReadOptionalNumber(comp, da, "Target Cell Size", 0.0);
                _qualityPreset = MeshingHelpers.NormalizeQualityPreset(
                    MeshingHelpers.ReadOptionalText(comp, da, "Quality Preset", "balanced"));
                MeshingHelpers.CollectRefinements(comp, da, "Refinements", _refinements);

                _projectDirectory = MeshingHelpers.ReadOptionalText(
                    comp, da, "Project Directory", Path.Combine(Path.GetTempPath(), "AeroGH"));

                var engineText = MeshingHelpers.ReadOptionalText(comp, da, "Engine", "OpenFOAM");
                _engine = MeshingHelpers.ParseEngine(engineText);
            }

            public override void DoWork(Action<double, string> report, CancellationToken token)
            {
                if (_domain == null || _geometry.Count == 0)
                    return;

                string detail = null;
                var provider = SolverRegistry.Get(_engine);
                if (provider == null || !provider.IsAvailable(out detail))
                {
                    AddMessage(GH_RuntimeMessageLevel.Warning,
                        $"Engine not available: {detail ?? "No provider registered for " + _engine + "."}");
                    return;
                }

                var spec = new MeshSpec
                {
                    Domain = _domain,
                    BaseCellSize = _cellSize,
                    QualityPreset = _qualityPreset,
                };
                spec.Geometry.AddRange(_geometry);
                spec.Refinements.AddRange(_refinements);

                var setup = new CaseSetup
                {
                    ProjectDirectory = _projectDirectory,
                    Name = "autoMesh",
                    Domain = _domain,
                    Mesh = spec,
                    Solver = new SolverConfig { Engine = _engine },
                    Run = new RunConfig(),
                };

                var sink = new WorkerProgressSink(report, _report);

                try
                {
                    report(0.05, "Writing case");
                    var caseHandle = provider.WriteCase(setup, sink);
                    token.ThrowIfCancellationRequested();

                    report(0.15, "Meshing");
                    _meshHandle = provider.Mesh(caseHandle, spec, sink, token);

                    if (_meshHandle == null)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Warning, "Meshing did not return a mesh handle.");
                        return;
                    }

                    if (_meshHandle.Report.Count > 0)
                        _report.AddRange(_meshHandle.Report);

                    if (!_meshHandle.IsValid)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Warning,
                            "Mesh was generated but failed quality checks. Review the Report output.");
                    }

                    report(1.0, "Done");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var err = AeroDiagnostics.Translate(ex, _engine);
                    AddMessage(GH_RuntimeMessageLevel.Warning, err.ToString());
                }
            }

            public override void SetData(IGH_DataAccess da)
            {
                if (_meshHandle == null)
                    return;

                da.SetData(0, new GH_MeshHandle(_meshHandle));
                da.SetData(1, _meshHandle.CellCount);
                da.SetDataList(2, _report.Count > 0 ? _report : _meshHandle.Report);
            }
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
