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
            inputs.AddText("Quality Preset", "Q",
                           "draft, balanced or fine. Sets both the background cell size (domain " +
                           "diagonal / 40, 80 or 120) and the surface refinement level (2, 3 or 5). " +
                           "Cost roughly triples from draft to balanced and again to fine.",
                           InputTier.Primary, "balanced");

            // Resolution and engine stay on the capsule. FluidX3D has no other accuracy
            // dial, and a hidden Engine input is how a definition silently stays on
            // OpenFOAM when the user thought they switched.
            inputs.AddInteger("Cells Across Building", "N",
                              "Cells spanning the narrowest building at the refined surface level. " +
                              "COST 732 asks for at least 10 in the region of interest. This is the " +
                              "accuracy dial; it overrides the preset's cell size.",
                              InputTier.Primary);
            inputs.AddNumber("Target Cell Size", "S",
                             "Background cell size in model units. Overrides both the preset and " +
                             "Cells Across Building. Halving it multiplies the cell count by eight.",
                             InputTier.Optional);
            inputs.AddInteger("Surface Refinement", "SR",
                              "snappyHexMesh refinement level on the buildings. Each level halves the " +
                              "cell size there and roughly quadruples the cells on the surface. " +
                              "Empty uses the quality preset.",
                              InputTier.Optional);
            inputs.AddInteger("Boundary Layers", "BL",
                              "Prism layers grown on walls and ground. 0 (the default) skips layer " +
                              "addition, which is the slowest and most failure-prone meshing stage. " +
                              "Wall functions need y+ in range rather than layers, so raise this only " +
                              "when surface quantities matter.",
                              InputTier.Optional, 0);
            inputs.AddGeneric("Refinements", "R", "Local refinement regions (from Refinement Region).",
                              InputTier.Optional, GH_ParamAccess.list);
            inputs.AddText("Project Directory", "P", "Root folder for case directories.",
                           InputTier.Optional);
            inputs.AddText("Engine", "E", "CFD engine name (e.g. OpenFOAM or FluidX3D).",
                           InputTier.Primary, "OpenFOAM");
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Mesh", "M", "Generated mesh handle.", () => new Param_MeshHandle());
            outputs.AddInteger("Cell Count", "N", "Total cell count.", InputTier.Optional);
            outputs.AddText("Report", "R", "Meshing log and checkMesh-style metrics.",
                            InputTier.Optional, GH_ParamAccess.list);
            outputs.AddNumber("Cell Size", "S",
                              "Background cell size actually used, in model units.", InputTier.Optional);
        }

        protected override AeroWorker CreateWorker() => new AutoMeshWorker();

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.AutoMesh);
        public override GH_Exposure Exposure => GH_Exposure.primary;

        private sealed class AutoMeshWorker : AeroWorker
        {
            private AeroDomain _domain;
            private readonly List<Rhino.Geometry.GeometryBase> _geometry = new List<Rhino.Geometry.GeometryBase>();
            private readonly List<RefinementRegion> _refinements = new List<RefinementRegion>();
            private double _cellSize;
            private int? _cellsAcross;
            private int? _surfaceRefinement;
            private int _layers;
            private string _qualityPreset = "balanced";
            private string _projectDirectory;
            private SolverEngine _engine = SolverEngine.OpenFoam;

            private MeshHandle _meshHandle;
            private double _resolvedCellSize;
            private readonly List<string> _report = new List<string>();

            public override void GetData(IGH_DataAccess da, AeroComponentBase parent)
            {
                var comp = (AutoMeshComponent)parent;

                var haveDomain = comp.RequireInput("Domain");
                var haveGeometry = comp.RequireInput("Geometry");
                if (!haveDomain || !haveGeometry)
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

                _cellSize = MeshingHelpers.ReadOptionalNumber(comp, da, "Target Cell Size", 0.0);
                _qualityPreset = MeshingHelpers.NormalizeQualityPreset(
                    MeshingHelpers.ReadOptionalText(comp, da, "Quality Preset", "balanced"));

                var cellsAcross = 0;
                if (comp.GetData(da, "Cells Across Building", ref cellsAcross) && cellsAcross > 0)
                    _cellsAcross = cellsAcross;

                var surfaceRefinement = -1;
                if (comp.GetData(da, "Surface Refinement", ref surfaceRefinement) && surfaceRefinement >= 0)
                    _surfaceRefinement = surfaceRefinement;

                _layers = 0;
                comp.GetData(da, "Boundary Layers", ref _layers);
                _layers = Math.Max(0, _layers);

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
                    CellsAcrossBuilding = _cellsAcross,
                    SurfaceRefinementLevel = _surfaceRefinement,
                    LayerCount = _layers,
                };
                spec.Geometry.AddRange(_geometry);
                spec.Refinements.AddRange(_refinements);

                _resolvedCellSize = spec.ResolveBaseCellSize();
                var background = spec.EstimateBackgroundCells();
                _report.Add($"Background grid: {background:N0} cells at {_resolvedCellSize:0.###} model units.");
                report(0.02, $"{Compact(background)} background cells");

                // The background grid is the floor on cost, and snappyHexMesh only adds to it.
                // Saying so before the wait starts is the difference between a considered
                // choice and a hang.
                if (background > 5_000_000)
                {
                    AddMessage(GH_RuntimeMessageLevel.Warning,
                        $"The background grid alone is {background:N0} cells before refinement. " +
                        "Raise Target Cell Size, lower Cells Across Building, or use the draft preset.");
                }

                var setup = new CaseSetup
                {
                    ProjectDirectory = _projectDirectory,
                    Name = "autoMesh",
                    Domain = _domain,
                    Mesh = spec,
                    Solver = new SolverConfig { Engine = _engine },
                    Run = new RunConfig(),
                };

                ReportCapabilityGaps(provider, setup);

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
                        AddMessage(GH_RuntimeMessageLevel.Error, "Meshing did not return a mesh handle.");
                        return;
                    }

                    if (_meshHandle.Report.Count > 0)
                        _report.AddRange(_meshHandle.Report);

                    if (!_meshHandle.IsValid)
                    {
                        AddMessage(GH_RuntimeMessageLevel.Warning,
                            "Mesh was generated but failed quality checks. Review the Report output.");
                    }

                    StatusMessage = $"{Compact(_meshHandle.CellCount)} cells";
                    report(1.0, "Done");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Meshing failed, so there is no mesh downstream. Reporting that as a
                    // warning leaves a grey capsule at the point where the definition broke.
                    var err = AeroDiagnostics.Translate(ex, _engine);
                    AddMessage(GH_RuntimeMessageLevel.Error, err.ToString());
                }
            }

            public override void SetData(IGH_DataAccess da)
            {
                if (_meshHandle == null)
                    return;

                var comp = (AutoMeshComponent)Parent;
                comp.SetData(da, "Mesh", new GH_MeshHandle(_meshHandle));
                comp.SetData(da, "Cell Count", _meshHandle.CellCount);
                comp.SetDataList(da, "Report", _report.Count > 0 ? _report : _meshHandle.Report);
                comp.SetData(da, "Cell Size", _resolvedCellSize);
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
