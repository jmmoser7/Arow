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
        {
            var solver = setup.Solver ?? new SolverConfig();
            var run = setup.Run ?? new RunConfig();
            var study = solver.Study;
            var thermal = study == StudyType.Buoyancy || study == StudyType.NaturalVentilation;

            Directory.CreateDirectory(caseDir);
            Directory.CreateDirectory(Path.Combine(caseDir, "system"));
            Directory.CreateDirectory(Path.Combine(caseDir, "constant"));
            Directory.CreateDirectory(Path.Combine(caseDir, "0"));

            var app = ResolveApplication(solver);
            var patches = BuildPatchMap(setup.BoundaryConditions, setup.Domain);

            WriteText(Path.Combine(caseDir, "system", "controlDict"), BuildControlDict(app, run, solver, study));
            WriteText(Path.Combine(caseDir, "system", "fvSchemes"), BuildFvSchemes(solver));
            WriteText(Path.Combine(caseDir, "system", "fvSolution"), BuildFvSolution(solver, run, patches, thermal));
            WriteText(Path.Combine(caseDir, "constant", "transportProperties"), BuildTransportProperties(solver, thermal));
            WriteText(Path.Combine(caseDir, "constant", "turbulenceProperties"), BuildTurbulenceProperties(solver));

            WriteText(Path.Combine(caseDir, "0", "U"), BuildUField(patches, setup.BoundaryConditions, solver));
            WriteText(Path.Combine(caseDir, "0", "p"), BuildPField(patches, thermal));
            if (solver.Turbulence != TurbulenceModel.Laminar)
            {
                WriteText(Path.Combine(caseDir, "0", "k"), BuildKField(patches, setup.BoundaryConditions, solver));
                if (UsesEpsilon(solver.Turbulence))
                    WriteText(Path.Combine(caseDir, "0", "epsilon"), BuildEpsilonField(patches, setup.BoundaryConditions, solver));
                else
                    WriteText(Path.Combine(caseDir, "0", "omega"), BuildOmegaField(patches, setup.BoundaryConditions, solver));
                WriteText(Path.Combine(caseDir, "0", "nut"), BuildNutField(patches));
            }

            if (thermal)
                WriteText(Path.Combine(caseDir, "0", "T"), BuildTField(patches, setup.BoundaryConditions, solver));

            progress?.Report(1.0, $"Case written to {caseDir}");
        }

        public static string ResolveApplication(SolverConfig solver)
        {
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

        public static void WriteBlockMeshDict(MeshSpec spec, string caseDir)
        {
            var domain = spec.Domain;
            if (domain == null)
                throw new InvalidOperationException("MeshSpec.Domain is required for blockMesh.");

            var b = domain.Bounds;
            if (!b.IsValid)
                throw new InvalidOperationException("Domain bounds are invalid.");

            var cellSize = ResolveBaseCellSize(spec);
            var dx = Math.Max(b.Max.X - b.Min.X, cellSize);
            var dy = Math.Max(b.Max.Y - b.Min.Y, cellSize);
            var dz = Math.Max(b.Max.Z - b.Min.Z, cellSize);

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
            sb.AppendLine($"    ({F(b.Min.X)} {F(b.Min.Y)} {F(b.Min.Z)})");
            sb.AppendLine($"    ({F(b.Max.X)} {F(b.Min.Y)} {F(b.Min.Z)})");
            sb.AppendLine($"    ({F(b.Max.X)} {F(b.Max.Y)} {F(b.Min.Z)})");
            sb.AppendLine($"    ({F(b.Min.X)} {F(b.Max.Y)} {F(b.Min.Z)})");
            sb.AppendLine($"    ({F(b.Min.X)} {F(b.Min.Y)} {F(b.Max.Z)})");
            sb.AppendLine($"    ({F(b.Max.X)} {F(b.Min.Y)} {F(b.Max.Z)})");
            sb.AppendLine($"    ({F(b.Max.X)} {F(b.Max.Y)} {F(b.Max.Z)})");
            sb.AppendLine($"    ({F(b.Min.X)} {F(b.Max.Y)} {F(b.Max.Z)})");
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
            var (surfMin, surfMax) = QualitySurfaceLevels(spec.QualityPreset);
            var loc = LocationInMesh(b);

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
            sb.AppendLine("addLayers       false;");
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
        {
            var path = Path.Combine(caseDir, "system", "controlDict");
            var app = ResolveApplication(solver);
            var endTime = solver.Study == StudyType.TransientWind
                ? (run.EndTime ?? run.MaxIterations)
                : run.MaxIterations;

            var sb = new StringBuilder();
            sb.AppendLine("FoamFile");
            sb.AppendLine("{");
            sb.AppendLine("    version     2.0;");
            sb.AppendLine("    format      ascii;");
            sb.AppendLine("    class       dictionary;");
            sb.AppendLine("    object      controlDict;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine($"application     {app};");
            sb.AppendLine("startFrom       latestTime;");
            sb.AppendLine("startTime       0;");
            sb.AppendLine($"stopAt          endTime;");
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

            if (solver.Study == StudyType.TransientWind && run.MaxCourant.HasValue)
            {
                sb.AppendLine();
                sb.AppendLine("adjustTimeStep  yes;");
                sb.AppendLine($"maxCo           {F(run.MaxCourant.Value)};");
            }

            WriteText(path, sb.ToString());
        }

        private static string BuildControlDict(string application, RunConfig run, SolverConfig solver, StudyType study)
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
            sb.AppendLine($"application     {application};");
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

            sb.AppendLine();
            sb.AppendLine("relaxationFactors");
            sb.AppendLine("{");
            sb.AppendLine("    fields");
            sb.AppendLine("    {");
            sb.AppendLine("        p               0.3;");
            sb.AppendLine("        U               0.7;");
            if (solver.Turbulence != TurbulenceModel.Laminar)
            {
                sb.AppendLine("        k               0.7;");
                sb.AppendLine("        omega           0.7;");
                sb.AppendLine("        epsilon         0.7;");
            }
            if (thermal)
                sb.AppendLine("        T               0.7;");
            sb.AppendLine("    }");
            sb.AppendLine("    equations");
            sb.AppendLine("    {");
            sb.AppendLine("        U               0.7;");
            sb.AppendLine("        \"U.*\"           0.7;");
            sb.AppendLine("    }");
            sb.AppendLine("}");

            return sb.ToString();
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
            sb.AppendLine($"nu              {FmtSci(OpenFoamDefaults.AirKinematicViscosity)};");

            if (thermal)
            {
                sb.AppendLine($"TRef            {F(solver.ReferenceTemperature)};");
                sb.AppendLine($"beta            {FmtSci(solver.ThermalExpansion)};");
                sb.AppendLine("rho             rhoRef;");
                sb.AppendLine("rhoRef          1.0;");
            }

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

        private static string BuildEpsilonField(
            IReadOnlyList<PatchInfo> patches,
            IReadOnlyList<BoundaryCondition> bcs,
            SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "epsilon", "(0 2 -3 0 0 0 0)");
            sb.AppendLine("internalField   uniform 0.1;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                var bc = bcs.FirstOrDefault(b => string.Equals(b.Name, patch.Name, StringComparison.OrdinalIgnoreCase));
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchEpsilonEntry(patch, bc, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string PatchEpsilonEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (patch.IsInlet)
                return $"type            fixedValue;\n        value           uniform {F(EstimateEpsilon(bc))};";
            if (patch.IsWall || patch.IsGround)
                return "type            epsilonWallFunction;\n        value           uniform 0.1;";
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

        private static string BuildUField(
            IReadOnlyList<PatchInfo> patches,
            IReadOnlyList<BoundaryCondition> bcs,
            SolverConfig solver)
        {
            var sb = FieldHeader("volVectorField", "U", "(0 1 -1)");
            sb.AppendLine("internalField   uniform (0 0 0);");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                var bc = bcs.FirstOrDefault(b => string.Equals(b.Name, patch.Name, StringComparison.OrdinalIgnoreCase));
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchUEntry(patch, bc, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildPField(IReadOnlyList<PatchInfo> patches, bool thermal)
        {
            var sb = FieldHeader("volScalarField", "p", "(0 2 -2 0 0 0 0)");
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

        private static string BuildKField(
            IReadOnlyList<PatchInfo> patches,
            IReadOnlyList<BoundaryCondition> bcs,
            SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "k", "(0 2 -2 0 0 0 0)");
            sb.AppendLine("internalField   uniform 0.1;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                var bc = bcs.FirstOrDefault(b => string.Equals(b.Name, patch.Name, StringComparison.OrdinalIgnoreCase));
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchKEntry(patch, bc, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildOmegaField(
            IReadOnlyList<PatchInfo> patches,
            IReadOnlyList<BoundaryCondition> bcs,
            SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "omega", "(0 0 -1 0 0 0 0)");
            sb.AppendLine("internalField   uniform 1;");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                var bc = bcs.FirstOrDefault(b => string.Equals(b.Name, patch.Name, StringComparison.OrdinalIgnoreCase));
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchOmegaEntry(patch, bc, solver));
                sb.AppendLine("    }");
            }
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string BuildNutField(IReadOnlyList<PatchInfo> patches)
        {
            var sb = FieldHeader("volScalarField", "nut", "(0 2 -1 0 0 0 0)");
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

        private static string BuildTField(
            IReadOnlyList<PatchInfo> patches,
            IReadOnlyList<BoundaryCondition> bcs,
            SolverConfig solver)
        {
            var sb = FieldHeader("volScalarField", "T", "(0 0 0 1 0 0 0)");
            sb.AppendLine($"internalField   uniform {F(solver.ReferenceTemperature)};");
            sb.AppendLine("boundaryField");
            sb.AppendLine("{");
            foreach (var patch in patches)
            {
                var bc = bcs.FirstOrDefault(b => string.Equals(b.Name, patch.Name, StringComparison.OrdinalIgnoreCase));
                sb.AppendLine($"    {patch.Name}");
                sb.AppendLine("    {");
                sb.AppendLine(PatchTEntry(patch, bc, solver));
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
                        var dir = FlowDirection(bc);
                        return AblInletVelocity(bc, dir);
                    case BoundaryKind.UniformInflow:
                        var u = InletVelocity(bc);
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

            return "type            zeroGradient;";
        }

        private static string PatchPEntry(PatchInfo patch)
        {
            if (patch.IsInlet)
                return "type            zeroGradient;";
            if (patch.IsOutlet)
                return "type            fixedValue;\n        value           uniform 0;";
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
            return "type            zeroGradient;";
        }

        private static string PatchOmegaEntry(PatchInfo patch, BoundaryCondition bc, SolverConfig solver)
        {
            if (bc?.Kind == BoundaryKind.AblInflow)
                return AblInletOmega(bc);
            if (patch.IsInlet && bc?.Kind == BoundaryKind.UniformInflow)
                return $"type            fixedValue;\n        value           uniform {F(EstimateOmega(bc))};";
            if (patch.IsWall || patch.IsGround)
                return "type            omegaWallFunction;\n        value           uniform 1;";
            return "type            zeroGradient;";
        }

        private static string PatchNutEntry(PatchInfo patch)
        {
            if (patch.IsWall || patch.IsGround)
                return "type            nutkWallFunction;\n        value           uniform 0;";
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
            var u = InletVelocity(bc);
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

        private static string AblInletOmega(BoundaryCondition bc)
        {
            return "type            atmBoundaryLayerInletOmega;\n" +
                   $"        Uref            {F(bc.ReferenceSpeed)};\n" +
                   $"        Zref            {F(bc.ReferenceHeight)};\n" +
                   $"        z0              uniform {F(bc.RoughnessZ0)};\n" +
                   $"        value           uniform {F(EstimateOmega(bc))};";
        }

        private static Vector3d FlowDirection(BoundaryCondition bc)
        {
            if (bc.Direction.HasValue && bc.Direction.Value.Length > 1e-9)
                return bc.Direction.Value;
            return MeteorologicalDirectionVector(bc.DirectionDegrees);
        }

        private static Vector3d InletVelocity(BoundaryCondition bc)
        {
            var dir = FlowDirection(bc);
            dir.Unitize();
            return dir * bc.ReferenceSpeed;
        }

        private static Vector3d MeteorologicalDirectionVector(double directionDegrees)
        {
            var rad = directionDegrees * Math.PI / 180.0;
            return new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0);
        }

        private static double EstimateK(BoundaryCondition bc)
        {
            var u = Math.Max(bc.ReferenceSpeed, 0.1);
            var z = Math.Max(bc.ReferenceHeight, 1.0);
            var z0 = Math.Max(bc.RoughnessZ0, 1e-4);
            var uStar = 0.4 * u / Math.Log(z / z0);
            return 1.5 * uStar * uStar;
        }

        private static double EstimateOmega(BoundaryCondition bc)
        {
            var k = EstimateK(bc);
            var nu = OpenFoamDefaults.AirKinematicViscosity;
            return Math.Sqrt(k) / (0.09 * nu);
        }

        internal sealed class PatchInfo
        {
            public string Name { get; set; }
            public bool IsInlet { get; set; }
            public bool IsOutlet { get; set; }
            public bool IsWall { get; set; }
            public bool IsGround { get; set; }
            public bool IsSymmetry { get; set; }
        }

        private static List<PatchInfo> BuildPatchMap(IReadOnlyList<BoundaryCondition> bcs, AeroDomain domain)
        {
            var list = new List<PatchInfo>();
            var index = 0;
            foreach (var bc in bcs ?? Enumerable.Empty<BoundaryCondition>())
            {
                var name = SanitizePatchName(string.IsNullOrWhiteSpace(bc.Name) ? $"{bc.Kind}_{index++}" : bc.Name);
                list.Add(new PatchInfo
                {
                    Name = name,
                    IsInlet = bc.Kind == BoundaryKind.AblInflow || bc.Kind == BoundaryKind.UniformInflow,
                    IsOutlet = bc.Kind == BoundaryKind.Outlet || bc.Kind == BoundaryKind.Opening,
                    IsWall = bc.Kind == BoundaryKind.Wall,
                    IsGround = bc.Kind == BoundaryKind.Ground,
                    IsSymmetry = bc.Kind == BoundaryKind.Symmetry,
                });
            }

            if (list.Count == 0)
            {
                list.AddRange(new[]
                {
                    new PatchInfo { Name = "inlet", IsInlet = true },
                    new PatchInfo { Name = "outlet", IsOutlet = true },
                    new PatchInfo { Name = "ground", IsGround = true, IsWall = true },
                    new PatchInfo { Name = "top", IsOutlet = false },
                    new PatchInfo { Name = "sides", IsWall = true },
                });
            }

            return list;
        }

        private static double ResolveBaseCellSize(MeshSpec spec)
        {
            if (spec.BaseCellSize > 0)
                return spec.BaseCellSize;

            var b = spec.Domain?.Bounds ?? BoundingBox.Unset;
            var diag = b.IsValid ? b.Diagonal.Length : 100.0;
            var preset = (spec.QualityPreset ?? "balanced").ToLowerInvariant();
            switch (preset)
            {
                case "draft": return Math.Max(diag / 40.0, 0.5);
                case "fine": return Math.Max(diag / 120.0, 0.1);
                default: return Math.Max(diag / 80.0, 0.25);
            }
        }

        private static (int min, int max) QualitySurfaceLevels(string preset)
        {
            switch ((preset ?? "balanced").ToLowerInvariant())
            {
                case "draft": return (1, 2);
                case "fine": return (3, 5);
                default: return (2, 3);
            }
        }

        private static Point3d LocationInMesh(BoundingBox b)
        {
            if (!b.IsValid)
                return new Point3d(0, 0, 0);

            var c = b.Center;
            c.Z = b.Min.Z + (b.Max.Z - b.Min.Z) * 0.05;
            return c;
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
