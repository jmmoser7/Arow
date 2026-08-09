using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Engines;
using Rhino.Geometry;

namespace AeroGH.Engines.OpenFoam
{
    internal static class OpenFoamDictionaryWriter
    {
        public static void WriteCase(CaseSetup setup, string caseDir, IProgressSink progress)
            => WriteCase(setup, caseDir, progress, openFoamMajorVersion: 0);

        public static void WriteCase(CaseSetup setup, string caseDir, IProgressSink progress,
            int openFoamMajorVersion)
        {
            var solver = setup.Solver ?? new SolverConfig();
            var run = setup.Run ?? new RunConfig();
            var study = solver.Study;
            var thermal = study == StudyType.Buoyancy || study == StudyType.NaturalVentilation;
            var modules = UsesSolverModules(openFoamMajorVersion);

            Directory.CreateDirectory(caseDir);
            Directory.CreateDirectory(Path.Combine(caseDir, "system"));
            Directory.CreateDirectory(Path.Combine(caseDir, "constant"));
            Directory.CreateDirectory(Path.Combine(caseDir, "0"));

            var patches = BuildPatchMap(setup.BoundaryConditions, setup.Domain);

            WriteText(Path.Combine(caseDir, "system", "controlDict"),
                      BuildControlDict(run, solver, study, openFoamMajorVersion));
            WriteText(Path.Combine(caseDir, "system", "fvSchemes"), BuildFvSchemes(solver));
            WriteText(Path.Combine(caseDir, "system", "fvSolution"), BuildFvSolution(solver, run, patches, thermal));

            // OpenFOAM 11 renamed the constant/ dictionaries: transportProperties became
            // physicalProperties and turbulenceProperties became momentumTransport.
            if (modules)
            {
                WriteText(Path.Combine(caseDir, "constant", "physicalProperties"),
                          BuildPhysicalProperties(solver, thermal));
                WriteText(Path.Combine(caseDir, "constant", "momentumTransport"),
                          BuildMomentumTransport(solver));
            }
            else
            {
                WriteText(Path.Combine(caseDir, "constant", "transportProperties"),
                          BuildTransportProperties(solver, thermal));
                WriteText(Path.Combine(caseDir, "constant", "turbulenceProperties"),
                          BuildTurbulenceProperties(solver));
            }

            WriteText(Path.Combine(caseDir, "0", "U"), BuildUField(patches, solver));
            WriteText(Path.Combine(caseDir, "0", "p"), BuildPField(patches, thermal));
            if (solver.Turbulence != TurbulenceModel.Laminar)
            {
                WriteText(Path.Combine(caseDir, "0", "k"), BuildKField(patches, solver));
                if (UsesEpsilon(solver.Turbulence))
                    WriteText(Path.Combine(caseDir, "0", "epsilon"), BuildEpsilonField(patches, solver));
                else
                    WriteText(Path.Combine(caseDir, "0", "omega"), BuildOmegaField(patches, solver));
                WriteText(Path.Combine(caseDir, "0", "nut"), BuildNutField(patches));
            }

            if (thermal)
                WriteText(Path.Combine(caseDir, "0", "T"), BuildTField(patches, solver));

            progress?.Report(1.0, $"Case written to {caseDir}");
        }

        /// <summary>OpenFOAM 12+ dispatches solvers as foamRun modules instead of standalone binaries.</summary>
        internal static bool UsesSolverModules(int openFoamMajorVersion) => openFoamMajorVersion >= 11;

        public static string ResolveApplication(SolverConfig solver)
            => ResolveApplication(solver, openFoamMajorVersion: 0);

        /// <summary>
        /// The controlDict <c>application</c> entry. OpenFOAM 12+ always runs <c>foamRun</c>
        /// and selects the physics through the separate <c>solver</c> entry.
        /// </summary>
        public static string ResolveApplication(SolverConfig solver, int openFoamMajorVersion)
        {
            if (UsesSolverModules(openFoamMajorVersion))
                return "foamRun";

            switch (solver.Study)
            {
                case StudyType.TransientWind:
                    return "pimpleFoam";
                case StudyType.Buoyancy:
                case StudyType.NaturalVentilation:
                    return "buoyantBoussinesqSimpleFoam";
                default:
                    return "simpleFoam";
            }
        }

        /// <summary>The foamRun module name for OpenFOAM 12+ (controlDict <c>solver</c> entry).</summary>
        public static string ResolveSolverModule(SolverConfig solver)
        {
            switch (solver.Study)
            {
                case StudyType.Buoyancy:
                case StudyType.NaturalVentilation:
                    return "buoyantFoam";
                default:
                    return "incompressibleFluid";
            }
        }

        /// <summary>The command line used to launch the solve.</summary>
        public static string ResolveRunCommand(SolverConfig solver, int openFoamMajorVersion)
        {
            var app = ResolveApplication(solver, openFoamMajorVersion);
            return UsesSolverModules(openFoamMajorVersion)
                ? $"{app} -solver {ResolveSolverModule(solver)}"
                : app;
        }

        public static void WriteBlockMeshDict(MeshSpec spec, string caseDir)
        {
            var domain = spec.Domain;
            if (domain == null)
                throw new InvalidOperationException("MeshSpec.Domain is required for blockMesh.");

            var b = domain.Bounds;
            if (!b.IsValid)
                throw new InvalidOperationException("Domain bounds are invalid.");

            var cellSize = ResolveBaseCellSize(spec);

            // Mesh the wind-aligned box, not its world bounding box. For a direction that is
            // not a multiple of 90 degrees the two differ substantially, and meshing the
            // bounding box would both waste cells and put the inlet at an angle to the flow.
            var corners = domain.Corners();
            var dx = Math.Max(domain.IsOriented ? domain.LocalExtents[0].Length : b.Max.X - b.Min.X, cellSize);
            var dy = Math.Max(domain.IsOriented ? domain.LocalExtents[1].Length : b.Max.Y - b.Min.Y, cellSize);
            var dz = Math.Max(domain.IsOriented ? domain.LocalExtents[2].Length : b.Max.Z - b.Min.Z, cellSize);

            var nx = Math.Max(1, (int)Math.Ceiling(dx / cellSize));
            var ny = Math.Max(1, (int)Math.Ceiling(dy / cellSize));
            var nz = Math.Max(1, (int)Math.Ceiling(dz / cellSize));

            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      blockMeshDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("convertToMeters 1;");
            sb.AppendLine();
            sb.AppendLine("vertices");
            sb.AppendLine("(");
            foreach (var c in corners)
                sb.AppendLine($"    ({F(c.X)} {F(c.Y)} {F(c.Z)})");
            sb.AppendLine(");");
            sb.AppendLine();
            sb.AppendLine("blocks");
            sb.AppendLine("(");
            sb.AppendLine($"    hex (0 1 2 3 4 5 6 7) ({nx} {ny} {nz}) simpleGrading (1 1 1)");
            sb.AppendLine(");");
            sb.AppendLine();
            sb.AppendLine("boundary");
            sb.AppendLine("(");
            sb.AppendLine("    xMin { type patch; faces ((0 4 7 3)); }");
            sb.AppendLine("    xMax { type patch; faces ((1 2 6 5)); }");
            sb.AppendLine("    yMin { type patch; faces ((0 1 5 4)); }");
            sb.AppendLine("    yMax { type patch; faces ((3 7 6 2)); }");
            sb.AppendLine("    zMin { type wall; faces ((0 3 2 1)); }");
            sb.AppendLine("    zMax { type patch; faces ((4 5 6 7)); }");
            sb.AppendLine(");");

            WriteText(Path.Combine(caseDir, "system", "blockMeshDict"), sb.ToString());
        }

        public static void WriteSnappyHexMeshDict(MeshSpec spec, string caseDir)
        {
            var domain = spec.Domain;
            var b = domain?.Bounds ?? BoundingBox.Unset;
            var cellSize = ResolveBaseCellSize(spec);
            var (surfMin, surfMax) = QualitySurfaceLevels(spec);
            var loc = LocationInMesh(domain);
            var layers = Math.Max(0, spec.LayerCount);

            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      snappyHexMeshDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("castellatedMesh true;");
            sb.AppendLine("snap            true;");
            sb.AppendLine($"addLayers       {(layers > 0 ? "true" : "false")};");
            sb.AppendLine();
            sb.AppendLine("geometry");
            sb.AppendLine("{");
            sb.AppendLine($"    {OpenFoamDefaults.GeometrySurfaceName}");
            sb.AppendLine("    {");
            sb.AppendLine($"        type triSurfaceMesh;");
            sb.AppendLine($"        file \"{OpenFoamDefaults.GeometryStlName}\";");
            sb.AppendLine("    }");

            var regionIndex = 0;
            foreach (var region in spec.Refinements)
            {
                var rb = RegionBounds(region);
                if (!rb.IsValid) continue;
                var name = SanitizePatchName(region.Label ?? $"refineRegion{regionIndex++}");
                sb.AppendLine($"    {name}");
                sb.AppendLine("    {");
                sb.AppendLine("        type searchableBox;");
                sb.AppendLine($"        min ({F(rb.Min.X)} {F(rb.Min.Y)} {F(rb.Min.Z)});");
                sb.AppendLine($"        max ({F(rb.Max.X)} {F(rb.Max.Y)} {F(rb.Max.Z)});");
                sb.AppendLine("    }");
            }

            sb.AppendLine("};");
            sb.AppendLine();
            sb.AppendLine("castellatedMeshControls");
            sb.AppendLine("{");
            sb.AppendLine("    maxLocalCells 1000000;");
            sb.AppendLine("    maxGlobalCells 20000000;");
            sb.AppendLine("    minRefinementCells 10;");
            sb.AppendLine("    maxLoadUnbalance 0.10;");
            sb.AppendLine("    nCellsBetweenLevels 3;");
            sb.AppendLine("    features ();");
            sb.AppendLine("    refinementSurfaces");
            sb.AppendLine("    {");
            sb.AppendLine($"        {OpenFoamDefaults.GeometrySurfaceName}");
            sb.AppendLine("        {");
            sb.AppendLine($"            level ({surfMin} {surfMax});");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    resolveFeatureAngle 30;");
            sb.AppendLine("    refinementRegions");
            sb.AppendLine("    {");

            regionIndex = 0;
            foreach (var region in spec.Refinements)
            {
                var rb = RegionBounds(region);
                if (!rb.IsValid) continue;
                var name = SanitizePatchName(region.Label ?? $"refineRegion{regionIndex++}");
                var level = Math.Max(1, region.Level);
                sb.AppendLine($"        {name}");
                sb.AppendLine("        {");
                sb.AppendLine($"            mode inside;");
                sb.AppendLine($"            levels ((1e15 {level}));");
                sb.AppendLine("        }");
            }

            sb.AppendLine("    }");
            sb.AppendLine($"    locationInMesh ({F(loc.X)} {F(loc.Y)} {F(loc.Z)});");
            sb.AppendLine("    allowFreeStandingZoneFaces true;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("snapControls");
            sb.AppendLine("{");
            sb.AppendLine("    nSmoothPatch 3;");
            sb.AppendLine("    tolerance 2.0;");
            sb.AppendLine("    nSolveIter 100;");
            sb.AppendLine("    nRelaxIter 5;");
            sb.AppendLine("    nFeatureSnapIter 10;");
            sb.AppendLine("    implicitFeatureSnap false;");
            sb.AppendLine("    explicitFeatureSnap true;");
            sb.AppendLine("    multiRegionFeatureSnap false;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("addLayersControls");
            sb.AppendLine("{");
            sb.AppendLine("    layers");
            sb.AppendLine("    {");
            if (layers > 0)
            {
                sb.AppendLine($"        \"{OpenFoamDefaults.GeometrySurfaceName}.*\"");
                sb.AppendLine("        {");
                sb.AppendLine($"            nSurfaceLayers {layers};");
                sb.AppendLine("        }");
                sb.AppendLine("        zMin");
                sb.AppendLine("        {");
                sb.AppendLine($"            nSurfaceLayers {layers};");
                sb.AppendLine("        }");
            }
            sb.AppendLine("    }");
            sb.AppendLine("    relativeSizes true;");
            sb.AppendLine("    expansionRatio 1.2;");
            sb.AppendLine("    finalLayerThickness 0.3;");
            sb.AppendLine("    minThickness 0.1;");
            sb.AppendLine("    nGrow 0;");
            sb.AppendLine("    featureAngle 60;");
            sb.AppendLine("    slipFeatureAngle 30;");
            sb.AppendLine("    nRelaxIter 5;");
            sb.AppendLine("    nSmoothSurfaceNormals 1;");
            sb.AppendLine("    nSmoothNormals 3;");
            sb.AppendLine("    nSmoothThickness 10;");
            sb.AppendLine("    maxFaceThicknessRatio 0.5;");
            sb.AppendLine("    maxThicknessToMedialRatio 0.3;");
            sb.AppendLine("    minMedialAxisAngle 90;");
            sb.AppendLine("    nBufferCellsNoExtrude 0;");
            sb.AppendLine("    nLayerIter 50;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("meshQualityControls");
            sb.AppendLine("{");
            sb.AppendLine("    maxNonOrtho 65;");
            sb.AppendLine("    maxBoundarySkewness 20;");
            sb.AppendLine("    maxInternalSkewness 4;");
            sb.AppendLine("    maxConcave 80;");
            sb.AppendLine("    minVol 1e-13;");
            sb.AppendLine("    minTetQuality 1e-30;");
            sb.AppendLine("    minArea -1;");
            sb.AppendLine("    minTwist 0.02;");
            sb.AppendLine("    minDeterminant 0.001;");
            sb.AppendLine("    minFaceWeight 0.02;");
            sb.AppendLine("    minVolRatio 0.01;");
            sb.AppendLine("    minTriangleTwist -1;");
            sb.AppendLine("    nSmoothScale 4;");
            sb.AppendLine("    errorReduction 0.75;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("writeFlags ( scalarLevels layerSets layerFields );");
            sb.AppendLine("mergeTolerance 1e-6;");

            WriteText(Path.Combine(caseDir, "system", "snappyHexMeshDict"), sb.ToString());
        }

        /// <summary>
        /// Geometric decomposition into <paramref name="cores"/> subdomains. The <c>simple</c>
        /// method is built in, so a parallel solve does not depend on scotch or metis being
        /// present in the installation.
        /// </summary>
        public static void WriteDecomposeParDict(string caseDir, int cores)
        {
            var (nx, ny, nz) = FactorSubdomains(cores);

            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      decomposeParDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"numberOfSubdomains {nx * ny * nz};");
            sb.AppendLine("method          simple;");
            sb.AppendLine();
            sb.AppendLine("simpleCoeffs");
            sb.AppendLine("{");
            sb.AppendLine($"    n               ({nx} {ny} {nz});");
            sb.AppendLine("    delta           0.001;");
            sb.AppendLine("}");

            WriteText(Path.Combine(caseDir, "system", "decomposeParDict"), sb.ToString());
        }

        /// <summary>
        /// Split <paramref name="cores"/> across the horizontal axes, alternating between
        /// them. A wind domain is far wider than it is tall, so splitting the vertical would
        /// only create large inter-processor faces for no gain.
        /// </summary>
        internal static (int x, int y, int z) FactorSubdomains(int cores)
        {
            var n = new[] { 1, 1, 1 };
            var remaining = Math.Max(1, cores);
            var next = 0;

            for (var factor = 2; factor <= remaining; factor++)
            {
                while (remaining % factor == 0)
                {
                    n[next++ % 2] *= factor;
                    remaining /= factor;
                }
            }

            return (n[0], n[1], n[2]);
        }

        public static void WriteSurfaceFeatureExtractDict(string caseDir)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      surfaceFeatureExtractDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"{OpenFoamDefaults.GeometryStlName}");
            sb.AppendLine("{");
            sb.AppendLine($"    extractionMethod    extractFromSurface;");
            sb.AppendLine($"    includedAngle       150;");
            sb.AppendLine("    writeObj            yes;");
            sb.AppendLine("};");

            WriteText(Path.Combine(caseDir, "system", "surfaceFeatureExtractDict"), sb.ToString());
        }

        public static void UpdateControlDictForSolve(string caseDir, SolverConfig solver, RunConfig run)
            => UpdateControlDictForSolve(caseDir, solver, run, openFoamMajorVersion: 0);

        public static void UpdateControlDictForSolve(string caseDir, SolverConfig solver, RunConfig run,
            int openFoamMajorVersion)
        {
            // Always start from time 0, never latestTime. AeroGH has no "continue a run"
            // operation, and every solve follows a fresh mesh and freshly written 0/
            // fields. Resuming from a leftover time directory would either skip the run
            // entirely (latest == endTime) or read fields written for a different mesh.
            var path = Path.Combine(caseDir, "system", "controlDict");
            WriteText(path, BuildControlDict(run, solver, solver.Study, openFoamMajorVersion));
        }

        private static string BuildControlDict(RunConfig run, SolverConfig solver, StudyType study,
            int openFoamMajorVersion)
        {
            var endTime = study == StudyType.TransientWind ? (run.EndTime ?? run.MaxIterations) : run.MaxIterations;
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      controlDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"application     {ResolveApplication(solver, openFoamMajorVersion)};");
            if (UsesSolverModules(openFoamMajorVersion))
                sb.AppendLine($"solver          {ResolveSolverModule(solver)};");
            sb.AppendLine("startFrom       startTime;");
            sb.AppendLine("startTime       0;");
            sb.AppendLine("stopAt          endTime;");
            sb.AppendLine($"endTime         {F(endTime)};");
            sb.AppendLine($"deltaT          {F(run.DeltaT ?? 1.0)};");
            sb.AppendLine("writeControl    timeStep;");
            sb.AppendLine($"writeInterval   {run.WriteInterval};");
            sb.AppendLine("purgeWrite      0;");
            sb.AppendLine("writeFormat     ascii;");
            sb.AppendLine("writePrecision  6;");
            sb.AppendLine("writeCompression off;");
            sb.AppendLine("timeFormat      general;");
            sb.AppendLine("timePrecision   6;");
            sb.AppendLine("runTimeModifiable true;");

            if (study == StudyType.TransientWind && run.MaxCourant.HasValue)
            {
                sb.AppendLine();
                sb.AppendLine("adjustTimeStep  yes;");
                sb.AppendLine($"maxCo           {F(run.MaxCourant.Value)};");
            }

            return sb.ToString();
        }

        private static string BuildFvSchemes(SolverConfig solver)
        {
            var robust = string.Equals(solver.SchemePreset, "robust", StringComparison.OrdinalIgnoreCase);
            var accurate = string.Equals(solver.SchemePreset, "accurate", StringComparison.OrdinalIgnoreCase);
            var grad = accurate ? "Gauss linear" : "cellLimited Gauss linear 1";
            var div = robust ? "bounded Gauss upwind" : (accurate ? "Gauss linearUpwind grad(U)" : "bounded Gauss linearUpwind grad(U)");
            var lap = accurate ? "Gauss linear corrected" : "Gauss linear limited corrected 0.5";

            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      fvSchemes;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("ddtSchemes");
            sb.AppendLine("{");
            sb.AppendLine(solver.Study == StudyType.TransientWind
                ? "    default         Euler;"
                : "    default         steadyState;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("gradSchemes");
            sb.AppendLine("{");
            sb.AppendLine($"    default         {grad};");
            sb.AppendLine("    grad(U)         cellLimited Gauss linear 1;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("divSchemes");
            sb.AppendLine("{");
            sb.AppendLine("    default         none;");
            sb.AppendLine($"    div(phi,U)      {div};");
            sb.AppendLine($"    div(phi,k)      {div};");
            sb.AppendLine($"    div(phi,omega)  {div};");
            sb.AppendLine($"    div(phi,epsilon) {div};");
            sb.AppendLine("    div((nuEff*dev2(T(grad(U))))) Gauss linear;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("laplacianSchemes");
            sb.AppendLine("{");
            sb.AppendLine($"    default         {lap};");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("interpolationSchemes");
            sb.AppendLine("{");
            sb.AppendLine("    default         linear;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("snGradSchemes");
            sb.AppendLine("{");
            sb.AppendLine("    default         corrected;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("wallDist");
            sb.AppendLine("{");
            sb.AppendLine("    method meshWave;");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildFvSolution(
            SolverConfig solver,
            RunConfig run,
            IReadOnlyList<PatchInfo> patches,
            bool thermal)
        {
            var crit = run.ConvergenceCriterion;
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      fvSolution;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("solvers");
            sb.AppendLine("{");
            sb.AppendLine("    p");
            sb.AppendLine("    {");
            sb.AppendLine("        solver          GAMG;");
            sb.AppendLine("        tolerance       1e-06;");
            sb.AppendLine("        relTol          0.1;");
            sb.AppendLine("        smoother        GaussSeidel;");
            sb.AppendLine("    }");
            sb.AppendLine("    pFinal");
            sb.AppendLine("    {");
            sb.AppendLine("        $p;");
            sb.AppendLine("        relTol          0;");
            sb.AppendLine("    }");
            sb.AppendLine("    U");
            sb.AppendLine("    {");
            sb.AppendLine("        solver          smoothSolver;");
            sb.AppendLine("        smoother        symGaussSeidel;");
            sb.AppendLine("        tolerance       1e-06;");
            sb.AppendLine("        relTol          0.1;");
            sb.AppendLine("    }");
            sb.AppendLine("    UFinal");
            sb.AppendLine("    {");
            sb.AppendLine("        $U;");
            sb.AppendLine("        relTol          0;");
            sb.AppendLine("    }");

            if (solver.Turbulence != TurbulenceModel.Laminar)
            {
                sb.AppendLine("    k");
                sb.AppendLine("    {");
                sb.AppendLine("        solver          smoothSolver;");
                sb.AppendLine("        smoother        symGaussSeidel;");
                sb.AppendLine("        tolerance       1e-06;");
                sb.AppendLine("        relTol          0.1;");
                sb.AppendLine("    }");
                sb.AppendLine("    omega");
                sb.AppendLine("    {");
                sb.AppendLine("        solver          smoothSolver;");
                sb.AppendLine("        smoother        symGaussSeidel;");
                sb.AppendLine("        tolerance       1e-06;");
                sb.AppendLine("        relTol          0.1;");
                sb.AppendLine("    }");
            }

            if (thermal)
            {
                sb.AppendLine("    T");
                sb.AppendLine("    {");
                sb.AppendLine("        solver          smoothSolver;");
                sb.AppendLine("        smoother        symGaussSeidel;");
                sb.AppendLine("        tolerance       1e-06;");
                sb.AppendLine("        relTol          0.1;");
                sb.AppendLine("    }");
            }

            sb.AppendLine("}");
            sb.AppendLine();

            if (solver.Study == StudyType.TransientWind)
            {
                sb.AppendLine("PIMPLE");
                sb.AppendLine("{");
                sb.AppendLine("    nOuterCorrectors    1;");
                sb.AppendLine("    nCorrectors         2;");
                sb.AppendLine("    nNonOrthogonalCorrectors 0;");
                sb.AppendLine("    pRefCell            0;");
                sb.AppendLine("    pRefValue           0;");
                sb.AppendLine("}");
            }
            else
            {
                sb.AppendLine("SIMPLE");
                sb.AppendLine("{");
                sb.AppendLine("    nNonOrthogonalCorrectors 0;");
                sb.AppendLine("    pRefCell        0;");
                sb.AppendLine("    pRefValue       0;");
                sb.AppendLine("    residualControl");
                sb.AppendLine("    {");
                sb.AppendLine($"        p               {FmtSci(crit)};");
                sb.AppendLine($"        U               {FmtSci(crit)};");
                if (solver.Turbulence != TurbulenceModel.Laminar)
                {
                    sb.AppendLine($"        k               {FmtSci(crit)};");
                    var turbField = TurbDissipationField(solver.Turbulence);
                    sb.AppendLine($"        {turbField}               {FmtSci(crit)};");
                }
                if (thermal)
                    sb.AppendLine($"        T               {FmtSci(crit)};");
                sb.AppendLine("    }");
                sb.AppendLine("}");
            }

            // Under-relaxation follows the scheme preset, because the two are the same
            // decision: robust discretisation with aggressive relaxation converges to a
            // smeared answer, and second-order schemes with loose relaxation diverge.
            var (relaxP, relaxU) = RelaxationFactors(solver.SchemePreset);

            sb.AppendLine();
            sb.AppendLine("relaxationFactors");
            sb.AppendLine("{");
            sb.AppendLine("    fields");
            sb.AppendLine("    {");
            sb.AppendLine($"        p               {F(relaxP)};");
            sb.AppendLine($"        U               {F(relaxU)};");
            if (solver.Turbulence != TurbulenceModel.Laminar)
            {
                sb.AppendLine($"        k               {F(relaxU)};");
                sb.AppendLine($"        omega           {F(relaxU)};");
                sb.AppendLine($"        epsilon         {F(relaxU)};");
            }
            if (thermal)
                sb.AppendLine($"        T               {F(relaxU)};");
            sb.AppendLine("    }");
            sb.AppendLine("    equations");
            sb.AppendLine("    {");
            sb.AppendLine($"        U               {F(relaxU)};");
            sb.AppendLine($"        \"U.*\"           {F(relaxU)};");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            return sb.ToString();
        }

        /// <summary>Pressure and momentum under-relaxation for a scheme preset.</summary>
        private static (double p, double u) RelaxationFactors(string preset)
        {
            switch ((preset ?? "balanced").ToLowerInvariant())
            {
                case "robust": return (0.2, 0.5);
                case "accurate": return (0.4, 0.8);
                default: return (0.3, 0.7);
            }
        }

        private static string BuildTransportProperties(SolverConfig solver, bool thermal)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      transportProperties;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"nu              {FmtSci(Viscosity(solver))};");

            if (thermal)
            {
                sb.AppendLine($"TRef            {F(solver.ReferenceTemperature)};");
                sb.AppendLine($"beta            {FmtSci(solver.ThermalExpansion)};");
                sb.AppendLine("rho             rhoRef;");
                sb.AppendLine("rhoRef          1.0;");
            }

            return sb.ToString();
        }

        /// <summary>OpenFOAM 11+ replacement for constant/transportProperties.</summary>
        private static string BuildPhysicalProperties(SolverConfig solver, bool thermal)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      physicalProperties;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("viscosityModel  constant;");
            sb.AppendLine($"nu              [0 2 -1 0 0 0 0] {FmtSci(Viscosity(solver))};");

            if (thermal)
            {
                sb.AppendLine($"TRef            {F(solver.ReferenceTemperature)};");
                sb.AppendLine($"beta            {FmtSci(solver.ThermalExpansion)};");
            }

            return sb.ToString();
        }

        /// <summary>OpenFOAM 11+ replacement for constant/turbulenceProperties.</summary>
        private static string BuildMomentumTransport(SolverConfig solver)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      momentumTransport;");
            sb.AppendLine("}");
            sb.AppendLine();

            if (solver.Turbulence == TurbulenceModel.Laminar)
            {
                sb.AppendLine("simulationType  laminar;");
                return sb.ToString();
            }

            sb.AppendLine("simulationType  RAS;");
            sb.AppendLine();
            sb.AppendLine("RAS");
            sb.AppendLine("{");
            // OpenFOAM 11+ renamed the RASModel key to model.
            sb.AppendLine("    model           " + RasModelName(solver.Turbulence) + ";");
            sb.AppendLine("    turbulence      on;");
            sb.AppendLine("    printCoeffs     on;");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildTurbulenceProperties(SolverConfig solver)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      turbulenceProperties;");
            sb.AppendLine("}");
            sb.AppendLine();

            if (solver.Turbulence == TurbulenceModel.Laminar)
            {
                sb.AppendLine("simulationType  laminar;");
                return sb.ToString();
            }

            sb.AppendLine("simulationType  RAS;");
            sb.AppendLine();
            sb.AppendLine("RAS");
            sb.AppendLine("{");
            sb.AppendLine("    RASModel        " + RasModelName(solver.Turbulence) + ";");
            sb.AppendLine("    turbulence      on;");
            sb.AppendLine("    printCoeffs     on;");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildEpsilonField(IReadOnlyList<PatchInfo> patches, SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "epsilon", "[0 2 -3 0 0 0 0]");
            sb.AppendLine("internalField   uniform 0.1;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchEpsilonEntry(patch, patch.Condition, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string PatchEpsilonEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (patch.IsInlet && bc != null)
                return $"type            fixedValue;\n        value           uniform {F(EstimateEpsilon(bc))};";
            if (patch.IsWall || patch.IsGround)
                return "type            epsilonWallFunction;\n        value           uniform 0.1;";
            if (patch.IsSlip)
                return "type            slip;";
            return "type            zeroGradient;";
        }

        private static double EstimateEpsilon(BoundaryCondition bc)
        {
            var k = EstimateK(bc);
            var z = Math.Max(bc.ReferenceHeight, 1.0);
            return 0.09 * k * Math.Sqrt(k) / z;
        }

        private static bool UsesEpsilon(TurbulenceModel model)
            => model == TurbulenceModel.KEpsilon || model == TurbulenceModel.RealizableKEpsilon;

        private static string BuildUField(IReadOnlyList<PatchInfo> patches, SolverConfig solver)
        {
            var sb = FieldHeader("volVectorField", "U", "[0 1 -1 0 0 0 0]");
            sb.AppendLine("internalField   uniform (0 0 0);");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchUEntry(patch, patch.Condition, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildPField(IReadOnlyList<PatchInfo> patches, bool thermal)
        {
            var sb = FieldHeader("volScalarField", "p", "[0 2 -2 0 0 0 0]");
            sb.AppendLine("internalField   uniform 0;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchPEntry(patch));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildKField(IReadOnlyList<PatchInfo> patches, SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "k", "[0 2 -2 0 0 0 0]");
            sb.AppendLine("internalField   uniform 0.1;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchKEntry(patch, patch.Condition, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildOmegaField(IReadOnlyList<PatchInfo> patches, SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "omega", "[0 0 -1 0 0 0 0]");
            sb.AppendLine("internalField   uniform 1;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchOmegaEntry(patch, patch.Condition, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildNutField(IReadOnlyList<PatchInfo> patches)
        {
            var sb = FieldHeader("volScalarField", "nut", "[0 2 -1 0 0 0 0]");
            sb.AppendLine("internalField   uniform 0;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchNutEntry(patch));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildTField(IReadOnlyList<PatchInfo> patches, SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "T", "[0 0 0 1 0 0 0]");
            sb.AppendLine($"internalField   uniform {F(solver.ReferenceTemperature)};");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchTEntry(patch, patch.Condition, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static StringBuilder FieldHeader(string cls, string name, string dimensions)
        {
            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine($"    class       {cls};");
            sb.AppendLine($"    object      {name};");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"dimensions      {dimensions};");
            return sb;
        }

        private static string PatchUEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (bc != null)
            {
                switch (bc.Kind)
                {
                    case BoundaryKind.AblInflow:
                        // Prefer the domain-driven flow stored on the patch: rotating the
                        // wind domain must rotate the ABL flowDirection with it.
                        var dir = patch.FlowDirection ?? FlowDirection(bc);
                        return AblInletVelocity(bc, dir);
                    case BoundaryKind.UniformInflow:
                        var flow = patch.FlowDirection ?? FlowDirection(bc);
                        GeometryMath.TryNormalize(ref flow);
                        var u = flow * bc.ReferenceSpeed;
                        return $"type            fixedValue;\n        value           uniform ({F(u.X)} {F(u.Y)} {F(u.Z)});";
                    case BoundaryKind.Outlet:
                        return "type            pressureInletOutletVelocity;\n        value           uniform (0 0 0);";
                    case BoundaryKind.Wall:
                    case BoundaryKind.Ground:
                        return "type            noSlip;";
                    case BoundaryKind.Slip:
                        return "type            slip;";
                    case BoundaryKind.Symmetry:
                        return "type            symmetry;";
                }
            }

            if (patch.IsWall)
                return "type            noSlip;";
            if (patch.IsSymmetry)
                return "type            symmetry;";
            if (patch.IsSlip)
                return "type            slip;";
            if (patch.IsOutlet)
                return "type            pressureInletOutletVelocity;\n        value           uniform (0 0 0);";

            return "type            zeroGradient;";
        }

        private static string PatchPEntry(PatchInfo patch)
        {
            if (patch.IsOutlet)
                return "type            fixedValue;\n        value           uniform 0;";
            if (patch.IsSlip)
                return "type            slip;";
            return "type            zeroGradient;";
        }

        private static string PatchKEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (bc?.Kind == BoundaryKind.AblInflow)
                return AblInletK(bc);
            if (patch.IsInlet && bc?.Kind == BoundaryKind.UniformInflow)
                return $"type            fixedValue;\n        value           uniform {F(EstimateK(bc))};";
            if (patch.IsWall || patch.IsGround)
                return "type            kqRWallFunction;\n        value           uniform 0.1;";
            if (patch.IsSlip)
                return "type            slip;";
            if (patch.IsOutlet)
                return "type            inletOutlet;\n        inletValue      uniform 0.1;\n        value           uniform 0.1;";
            return "type            zeroGradient;";
        }

        private static string PatchOmegaEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (bc?.Kind == BoundaryKind.AblInflow)
                return AblInletOmega(bc, solver);
            if (patch.IsInlet && bc?.Kind == BoundaryKind.UniformInflow)
                return $"type            fixedValue;\n        value           uniform {F(EstimateOmega(bc, solver))};";
            if (patch.IsWall || patch.IsGround)
                return "type            omegaWallFunction;\n        value           uniform 1;";
            if (patch.IsSlip)
                return "type            slip;";
            if (patch.IsOutlet)
                return "type            inletOutlet;\n        inletValue      uniform 1;\n        value           uniform 1;";
            return "type            zeroGradient;";
        }

        private static string PatchNutEntry(PatchInfo patch)
        {
            if (patch.IsWall || patch.IsGround)
                return "type            nutkWallFunction;\n        value           uniform 0;";
            if (patch.IsSlip)
                return "type            slip;";
            return "type            calculated;\n        value           uniform 0;";
        }

        private static string PatchTEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (bc?.Kind == BoundaryKind.Thermal)
            {
                switch (bc.ThermalMode)
                {
                    case ThermalBoundaryMode.FixedTemperature:
                        return $"type            fixedValue;\n        value           uniform {F(bc.Temperature)};";
                    case ThermalBoundaryMode.HeatFlux:
                        return $"type            fixedGradient;\n        gradient        uniform {F(bc.HeatFlux)};";
                    case ThermalBoundaryMode.Adiabatic:
                        return "type            zeroGradient;";
                }
            }

            if (patch.IsInlet)
                return $"type            fixedValue;\n        value           uniform {F(solver.ReferenceTemperature)};";
            if (patch.IsOutlet)
                return "type            zeroGradient;";
            if (patch.IsWall || patch.IsGround)
                return "type            zeroGradient;";
            return "type            zeroGradient;";
        }

        private static string AblInletVelocity(BoundaryCondition bc, Vector3d dir)
        {
            GeometryMath.TryNormalize(ref dir);
            var u = dir * (bc?.ReferenceSpeed ?? 0.0);
            return "type            atmBoundaryLayerInletVelocity;\n" +
                   $"        Uref            {F(bc.ReferenceSpeed)};\n" +
                   $"        Zref            {F(bc.ReferenceHeight)};\n" +
                   $"        z0              uniform {F(bc.RoughnessZ0)};\n" +
                   $"        flowDirection   ({F(dir.X)} {F(dir.Y)} {F(dir.Z)});\n" +
                   $"        value           uniform ({F(u.X)} {F(u.Y)} {F(u.Z)});";
        }

        private static string AblInletK(BoundaryCondition bc)
        {
            return "type            atmBoundaryLayerInletK;\n" +
                   $"        Uref            {F(bc.ReferenceSpeed)};\n" +
                   $"        Zref            {F(bc.ReferenceHeight)};\n" +
                   $"        z0              uniform {F(bc.RoughnessZ0)};\n" +
                   $"        value           uniform {F(EstimateK(bc))};";
        }

        private static string AblInletOmega(BoundaryCondition bc, SolverConfig solver)
        {
            return "type            atmBoundaryLayerInletOmega;\n" +
                   $"        Uref            {F(bc.ReferenceSpeed)};\n" +
                   $"        Zref            {F(bc.ReferenceHeight)};\n" +
                   $"        z0              uniform {F(bc.RoughnessZ0)};\n" +
                   $"        value           uniform {F(EstimateOmega(bc, solver))};";
        }

        private static Vector3d FlowDirection(BoundaryCondition bc) => BoundaryResolver.FlowDirection(bc);

        private static double EstimateK(BoundaryCondition bc) => AblProfile.TurbulentKineticEnergy(bc);

        private static double EstimateOmega(BoundaryCondition bc, SolverConfig solver)
        {
            var k = EstimateK(bc);
            return Math.Sqrt(k) / (0.09 * Viscosity(solver));
        }

        /// <summary>
        /// The kinematic viscosity the case runs at. Falls back to air so a setup assembled
        /// before the fluid became configurable still writes the value it always did.
        /// </summary>
        private static double Viscosity(SolverConfig solver)
            => solver != null && solver.KinematicViscosity > 0
                ? solver.KinematicViscosity
                : OpenFoamDefaults.AirKinematicViscosity;

        internal sealed class PatchInfo
        {
            public string Name { get; set; }
            public bool IsInlet { get; set; }
            public bool IsOutlet { get; set; }
            public bool IsWall { get; set; }
            public bool IsGround { get; set; }
            public bool IsSymmetry { get; set; }
            public bool IsSlip { get; set; }

            /// <summary>The user boundary condition driving this patch, if any.</summary>
            public BoundaryCondition Condition { get; set; }

            /// <summary>
            /// Analysis travel direction for inlet patches, taken from the domain wind frame
            /// when present so a rotated tunnel does not keep a world-locked velocity.
            /// </summary>
            public Vector3d? FlowDirection { get; set; }
        }

        /// <summary>
        /// Every entry in <c>constant/polyMesh/boundary</c> must appear in each 0/ field, so the
        /// patch map is driven by the mesh that <see cref="WriteBlockMeshDict"/> and snappyHexMesh
        /// actually produce (xMin/xMax/yMin/yMax/zMin/zMax plus the snapped geometry surface),
        /// not by the names of the supplied boundary conditions.
        ///
        /// Which condition belongs on which region is decided by <see cref="BoundaryResolver"/>,
        /// because that is physics every engine has to agree on. All that happens here is the
        /// translation from a neutral region to a blockMesh patch name and the patch flags the
        /// field writers switch on. Regions the user placed on their own surfaces have no
        /// blockMesh patch to land on and are reported instead of silently dropped.
        /// </summary>
        private static List<PatchInfo> BuildPatchMap(IReadOnlyList<BoundaryCondition> bcs, AeroDomain domain)
            => MapPatches(BoundaryResolver.Resolve(domain, bcs));

        private static List<PatchInfo> MapPatches(BoundaryLayout layout)
        {
            var list = new List<PatchInfo>();

            foreach (var resolved in layout.Regions)
            {
                var region = resolved.Region;
                if (region == null) continue;

                switch (region.Kind)
                {
                    case RegionKind.InflowFace:
                        list.Add(new PatchInfo
                        {
                            Name = PatchName(region.Face),
                            IsInlet = true,
                            Condition = resolved.Source,
                            FlowDirection = layout.FlowDirection,
                        });
                        break;

                    case RegionKind.OutflowFace:
                        list.Add(new PatchInfo
                        {
                            Name = PatchName(region.Face),
                            IsOutlet = true,
                            Condition = resolved.Source,
                        });
                        break;

                    case RegionKind.LateralFace:
                    case RegionKind.TopFace:
                        list.Add(new PatchInfo
                        {
                            Name = PatchName(region.Face),
                            IsSlip = true,
                            Condition = resolved.Source,
                        });
                        break;

                    case RegionKind.Ground:
                        list.Add(new PatchInfo
                        {
                            Name = PatchName(region.Face),
                            IsWall = true,
                            IsGround = true,
                            Condition = resolved.Source,
                        });
                        break;

                    case RegionKind.GeometrySurface:
                        list.Add(new PatchInfo
                        {
                            Name = OpenFoamDefaults.GeometrySurfaceName,
                            IsWall = true,
                            Condition = resolved.Source,
                        });
                        break;

                    default:
                        // snappyHexMesh merges every immersed surface into one patch, so a
                        // condition attached to a user surface has nowhere of its own to go.
                        layout.Unplaced.Add(
                            $"{resolved.Role} boundary '{resolved.Source?.Name ?? "unnamed"}' was not applied: " +
                            "OpenFOAM merges immersed geometry into a single patch.");
                        break;
                }
            }

            return list;
        }

        private static string PatchName(DomainFace? face)
        {
            switch (face)
            {
                case DomainFace.XMin: return "xMin";
                case DomainFace.XMax: return "xMax";
                case DomainFace.YMin: return "yMin";
                case DomainFace.YMax: return "yMax";
                case DomainFace.ZMin: return "zMin";
                case DomainFace.ZMax: return "zMax";
                default: return OpenFoamDefaults.GeometrySurfaceName;
            }
        }

        private static double ResolveBaseCellSize(MeshSpec spec) => spec.ResolveBaseCellSize();

        private static (int min, int max) QualitySurfaceLevels(MeshSpec spec)
        {
            var level = spec.ResolveSurfaceLevel();
            return (Math.Max(0, level - 1), level);
        }

        /// <summary>
        /// A point in the fluid, just above the floor and clear of the buildings. It must be
        /// inside the rotated tunnel, not inside its world bounding box, or snappyHexMesh
        /// keeps the wrong side of the geometry.
        /// </summary>
        private static Point3d LocationInMesh(AeroDomain domain)
        {
            if (domain != null && domain.IsOriented)
            {
                var f = domain.Frame.Value;
                var x = domain.LocalExtents[0];
                var y = domain.LocalExtents[1];
                var z = domain.LocalExtents[2];

                // Halfway along the upstream clearance: guaranteed fluid, because the
                // buildings start where that clearance ends. Anywhere the geometry might
                // reach — including the middle of the domain — risks seeding snappyHexMesh
                // inside a building, in which case it keeps the inside and silently returns
                // a mesh with no tunnel walls at all.
                var upstreamEnd = GeometryStartAlongFlow(domain, f, x);
                var seedX = (x.T0 + upstreamEnd) * 0.5;

                return f.PointAt(seedX, y.Mid, z.T0 + z.Length * 0.05);
            }

            var b = domain?.Bounds ?? BoundingBox.Unset;
            if (!b.IsValid)
                return new Point3d(0, 0, 0);

            var c = b.Center;
            c.Z = b.Min.Z + (b.Max.Z - b.Min.Z) * 0.05;
            return c;
        }

        /// <summary>
        /// Frame-X coordinate where the geometry envelope begins. Falls back to a tenth of
        /// the way in from the inlet when the domain does not know its geometry.
        /// </summary>
        private static double GeometryStartAlongFlow(AeroDomain domain, Plane frame, Interval x)
        {
            var g = domain.GeometryBounds;
            if (!g.IsValid)
                return x.T0 + x.Length * 0.1;

            var min = double.MaxValue;
            foreach (var corner in g.GetCorners())
            {
                var along = GeometryMath.ProjectOntoAxis(corner, frame.Origin, frame.XAxis);
                if (along < min) min = along;
            }

            return min > x.T0 ? min : x.T0 + x.Length * 0.1;
        }

        private static BoundingBox RegionBounds(RefinementRegion region)
        {
            if (region?.Zone == null)
                return BoundingBox.Unset;

            return region.Zone.GetBoundingBox(true);
        }

        private static string RasModelName(TurbulenceModel model)
        {
            switch (model)
            {
                case TurbulenceModel.KEpsilon:
                case TurbulenceModel.RealizableKEpsilon:
                    return "kEpsilon";
                case TurbulenceModel.Laminar:
                    return "laminar";
                default:
                    return "kOmegaSST";
            }
        }

        private static string TurbDissipationField(TurbulenceModel model)
        {
            return model == TurbulenceModel.KEpsilon || model == TurbulenceModel.RealizableKEpsilon
                ? "epsilon"
                : "omega";
        }

        internal static string SanitizePatchName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "patch";

            var chars = name.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray();
            var sanitized = new string(chars);
            if (char.IsDigit(sanitized[0]))
                sanitized = "p_" + sanitized;
            return sanitized;
        }

        private static void WriteText(string path, string content)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, content, Encoding.ASCII);
        }

        private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

        private static string FmtSci(double v) => v.ToString("0.####E+0", CultureInfo.InvariantCulture);
    }
}
