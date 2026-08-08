using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>A local mesh-refinement instruction (zone + level).</summary>
    public sealed class RefinementRegion
    {
        public GeometryBase Zone { get; set; }
        public int Level { get; set; } = 1;
        public string Label { get; set; }
    }

    /// <summary>
    /// The recipe for meshing (consumed by <see cref="ISolverProvider.Mesh"/>).
    ///
    /// Superseded by <see cref="ResolutionIntent"/>. This type mixed the neutral accuracy
    /// dial with snappyHexMesh-only knobs (surface levels, prism layers, grading), which
    /// have no counterpart on a uniform lattice. The neutral part now lives in the intent
    /// and the sizing math is delegated there so both shapes always agree; the engine-only
    /// knobs survive here and are carried to OpenFOAM through the settings bag.
    /// </summary>
    public sealed class MeshSpec
    {
        public AeroDomain Domain { get; set; }

        /// <summary>Geometry to mesh around (buildings/terrain) as Breps or Meshes.</summary>
        public List<GeometryBase> Geometry { get; } = new List<GeometryBase>();

        /// <summary>Background/base cell size in model units. If 0, derived from the quality preset.</summary>
        public double BaseCellSize { get; set; }

        /// <summary>Named quality preset: "draft", "balanced", or "fine".</summary>
        public string QualityPreset { get; set; } = "balanced";

        /// <summary>
        /// Target number of cells across the narrowest building, at the refined surface
        /// level. This is the accuracy dial the guidelines are written in: COST 732 asks for
        /// at least 10 across each side in the region of interest. Null derives the cell
        /// size from the quality preset instead.
        /// </summary>
        public int? CellsAcrossBuilding { get; set; }

        /// <summary>snappyHexMesh surface refinement level. Null uses the quality preset.</summary>
        public int? SurfaceRefinementLevel { get; set; }

        /// <summary>Prism layers grown on walls. 0 disables layer addition (the default).</summary>
        public int LayerCount { get; set; }

        public List<RefinementRegion> Refinements { get; } = new List<RefinementRegion>();

        /// <summary>Boundary-layer expansion ratios for near-wall grading (RANS track).</summary>
        public double[] GradingRatios { get; set; }

        /// <summary>Advanced overrides (e.g. snappyHexMesh feature angles, layer counts).</summary>
        public AeroSettings Advanced { get; set; }

        /// <summary>
        /// Restate the neutral part of this spec as a <see cref="ResolutionIntent"/>, with
        /// the snappyHexMesh-only knobs moved into the settings bag.
        /// </summary>
        public ResolutionIntent ToIntent()
        {
            var intent = new ResolutionIntent
            {
                Domain = Domain,
                BaseCellSize = BaseCellSize,
                QualityPreset = QualityPreset,
                CellsAcrossBuilding = CellsAcrossBuilding,
                RefinementDepth = SurfaceRefinementLevel,
            };
            intent.Refinements.AddRange(Refinements);

            var bag = Advanced?.Duplicate() ?? new AeroSettings(SettingsSchema.OpenFoamSnappy);
            if (LayerCount > 0)
                bag.Set(SettingsSchema.LayerCount, LayerCount);
            if (GradingRatios != null && GradingRatios.Length > 0)
                bag.Set(SettingsSchema.GradingRatios, GradingRatios);
            if (SurfaceRefinementLevel.HasValue)
                bag.Set(SettingsSchema.SurfaceRefinementLevel, SurfaceRefinementLevel.Value);
            intent.Advanced = bag;

            return intent;
        }

        /// <summary>Rebuild a spec from an intent, unpacking the engine-only knobs again.</summary>
        public static MeshSpec FromIntent(ResolutionIntent intent, IEnumerable<GeometryBase> geometry)
        {
            if (intent == null) return null;

            var spec = new MeshSpec
            {
                Domain = intent.Domain,
                BaseCellSize = intent.BaseCellSize,
                QualityPreset = intent.QualityPreset,
                CellsAcrossBuilding = intent.CellsAcrossBuilding,
                SurfaceRefinementLevel = intent.RefinementDepth,
                Advanced = intent.Advanced,
            };
            spec.Refinements.AddRange(intent.Refinements);

            if (geometry != null)
                spec.Geometry.AddRange(geometry);

            if (intent.Advanced != null)
            {
                if (intent.Advanced.TryGet<int>(SettingsSchema.LayerCount, out var layers))
                    spec.LayerCount = layers;
                if (intent.Advanced.TryGet<double[]>(SettingsSchema.GradingRatios, out var grading))
                    spec.GradingRatios = grading;
            }

            return spec;
        }

        /// <summary>
        /// The background cell size this spec resolves to, in model units. Every engine
        /// starts from a Cartesian background grid, so this is where cost is decided and it
        /// belongs with the spec rather than inside one engine's dictionary writer.
        /// </summary>
        public double ResolveBaseCellSize() => ToIntent().ResolveBaseCellSize();

        /// <summary>Surface refinement level: the explicit override, else the preset's.</summary>
        public int ResolveSurfaceLevel() => ToIntent().ResolveRefinementDepth();

        /// <summary>Cells in the background grid, before any surface refinement.</summary>
        public long EstimateBackgroundCells() => ToIntent().EstimateBackgroundCells();
    }

    /// <summary>
    /// The committed discretization of a case: the engine has decided how the domain is
    /// divided into cells, and for a mesh-based engine has generated them on disk.
    ///
    /// Not every engine writes a mesh. A lattice code derives its grid from the domain and
    /// voxelizes at run time, so for those this handle carries a plan rather than a
    /// directory of mesh files - which is the useful half anyway, because the cost and
    /// stability of the run are known from the plan alone.
    /// </summary>
    public sealed class MeshHandle
    {
        /// <summary>Case directory containing constant/polyMesh (OpenFOAM) or grid files (LBM).</summary>
        public string CaseDirectory { get; set; }

        public SolverEngine Engine { get; set; }

        public long CellCount { get; set; }

        public bool IsValid { get; set; }

        /// <summary>How the domain was divided up.</summary>
        public DiscretizationStrategy Strategy { get; set; } = DiscretizationStrategy.BodyFittedUnstructured;

        /// <summary>
        /// What the engine committed to, including the unit system the solve will run in.
        /// Null for a handle produced before planning existed.
        /// </summary>
        public DiscretizationPlan Plan { get; set; }

        /// <summary>
        /// The domain the mesh was built from. The solve needs it to know which boundary
        /// patch is the inlet: for a wind-aligned box those patch names follow the domain's
        /// own frame rather than the world axes.
        /// </summary>
        public AeroDomain Domain { get; set; }

        /// <summary>Optional preview mesh of the domain surface for viewport feedback.</summary>
        public Mesh Preview { get; set; }

        /// <summary>checkMesh-style metrics and advisories.</summary>
        public List<string> Report { get; } = new List<string>();

        public override string ToString()
            => $"MeshHandle({Engine}, {Strategy}, {CellCount:N0} cells, {(IsValid ? "valid" : "INVALID")})";
    }
}
