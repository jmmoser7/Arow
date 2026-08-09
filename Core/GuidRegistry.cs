using System;

namespace AeroGH.Core
{
    /// <summary>
    /// Central, pre-allocated GUID table for every AeroGH component and custom
    /// parameter. Sub-agents MUST reference these constants in their
    /// <c>ComponentGuid</c> overrides instead of generating new GUIDs, so that:
    ///   (a) no two parallel workstreams collide on an ID, and
    ///   (b) GUIDs never change after release (old .gh/.ghx files keep loading).
    /// Each GUID is permanent. Never edit an existing value.
    /// </summary>
    public static class GuidRegistry
    {
        // ---- 01 | Geometry --------------------------------------------------
        public const string WindDomainBox = "300bfcb8-5e75-49e7-9bee-547b74213910";
        public const string WindDomainCylindrical = "0abc6a1f-3c78-4c0d-972f-2593b1499e10";
        public const string TerrainDomain = "f8a612f8-ab1f-48f9-8b9f-cb0d19dfc228";
        public const string DomainInspector = "a38c2a77-f0ba-4d2e-bf23-8db1ba687dce";

        // ---- 02 | Boundary --------------------------------------------------
        public const string AblInflow = "96de8a6d-3652-4023-a87a-602f32de4f80";
        public const string UniformInflow = "95ea0f11-f65d-45de-a13e-acfba5302649";
        public const string BoundaryTag = "f8e393af-19fa-45a5-a0da-22edca4ea7d3";
        public const string ThermalBoundary = "0b16f20e-d03a-4862-b99e-1220886313c4";
        public const string PorousZone = "254a264a-da00-4c62-ad84-2ce04583a890";
        public const string OpeningVent = "c695e45c-de34-4b9c-84ad-9f813df61cab";

        // ---- 03 | Meshing ---------------------------------------------------
        public const string AutoMesh = "bcc76307-78f1-46ae-9583-7cb0ce66614f";
        public const string RefinementRegion = "168e3772-c458-4c22-8e29-3427a3eea387";
        public const string MeshGrading = "40cc757a-cf80-4898-aaf4-763e93327368";
        public const string MeshQualityCheck = "07d4c2d8-b816-434e-9ac9-3bf637d6106f";

        // ---- 04 | Solver ----------------------------------------------------
        public const string SolverSettings = "70e1f3dc-6035-43dd-860a-c4a9eb1cd25d";
        public const string RunSettings = "09652fac-4b40-435e-b96c-eed072815b2e";
        public const string WindSimulation = "3843ea60-6f7c-4951-96e7-3b093dcc51b2";
        public const string MultiDirectionRun = "4c6ebd8e-fef9-4bed-ac5e-812e72c920bf";
        public const string TransientSimulation = "6cf0ec49-2bd9-402d-8cea-7f24763c1bce";
        public const string CloudRunner = "172a0b16-9360-4905-8c1e-8423b1323c0c";

        // ---- 05 | Buoyancy --------------------------------------------------
        public const string BuoyancySimulation = "c8e922bd-5510-47ff-98c8-128ab76304a1";
        public const string StackPlumeSetup = "86787584-4b5d-4edd-9fee-a7ed04b567e4";
        public const string ThermalCoupling = "46239a1a-4de4-4963-b462-cf524687b6a6";
        public const string VentilationMetrics = "fd9143ff-31b0-4423-8528-a99c1e80045e";

        // ---- 06 | Results ---------------------------------------------------
        public const string LoadResults = "06e2be61-e805-4812-91b7-c95f6d3ed29c";
        public const string ProbePoints = "3e5df510-553a-4dc7-9841-3deb6f75fbd9";
        public const string SectionPlaneField = "b77ec867-7c53-4431-956b-18339ebd218c";
        public const string SurfaceField = "bc55db1d-4930-495d-a438-52058b5e4870";
        public const string WindFactors = "593c2a80-ad38-4fa1-b1d8-d5f144f9c9ea";
        public const string ConvergenceInspector = "5f57e515-f153-43d9-ae85-d9ab16062db4";

        // ---- 07 | Visualization --------------------------------------------
        public const string Streamlines = "0889e908-ec6a-42de-8eb6-3049366113c6";
        public const string PathlineParticleTrace = "7da39ddf-f284-4a62-99b5-cb2eeae69fa7";
        public const string VectorGlyphs = "5df7fb86-5ac7-485a-9465-79637325d20b";
        public const string Isosurface = "494f6e8a-1853-48dc-b498-4bd9c9476188";
        public const string ResultLegend = "407dc3c7-8cc2-443d-af7a-8b5d42fa48c7";

        // ---- 08 | Wind & Climate -------------------------------------------
        public const string EpwWindStatistics = "a61a9bf3-5b6b-4b0c-801b-36bb9c874ac9";
        public const string PedestrianWindComfort = "2449c010-f861-48be-8fb7-03be0812134c";
        public const string UtciOutdoorComfort = "8dca097f-6cbe-4611-838a-6d8eff2c2249";
        public const string WindRoseCluster = "520aac45-701a-4c5a-a152-2069af5c046b";

        // ---- 09 | Utilities -------------------------------------------------
        public const string InstallEngines = "1a83fa81-d50f-4f4e-a7b8-bb392a2abedb";
        public const string TemplateLoader = "550ade53-6424-44d3-b566-19b5649634c4";
        public const string CaseManager = "32e5f891-9c92-44e6-ac00-ede8abd3a2df";
        public const string Diagnostics = "ecb427a1-7924-4884-bb90-4755cf3f3015";
        public const string ExportToParaView = "a6768b22-8794-400b-b96f-1b09f5a4beee";

        // ---- Engine-specific pipelines --------------------------------------
        // OpenFOAM keeps meshing and solving apart: snappyHexMesh output lives in
        // constant/polyMesh and survives a re-written dictionary set, so a solve can be
        // re-run with new boundaries without re-meshing.
        public const string OpenFoamMesh = "9b1f58f3-ee90-4387-ab34-4e1e0f7c475f";
        public const string OpenFoamSolve = "e8bafe3b-235c-46a7-9e6f-39bb025eeec7";

        // FluidX3D compiles the case: geometry and boundaries are baked into setup.cpp
        // before the binary exists, so write, compile and run are one indivisible step.
        public const string FluidX3dSimulation = "17971dd4-f3fa-4b42-b6a0-322902494156";

        // ---- 00 | Lists (value list pickers) --------------------------------
        public const string ValueListEngine = "f70f7ed4-59b0-453b-944f-4abfeb4e31df";
        public const string ValueListTurbulence = "7ecb2b0d-7ec2-42cf-8b16-eb2991aa9889";
        public const string ValueListScheme = "57a8cbf4-7923-4a28-8538-793ccd356242";
        public const string ValueListStudyType = "6436c21e-bc32-41fe-b897-66f663267ed7";
        public const string ValueListMeshQuality = "e75af0cf-bc91-4992-b5ff-6e5641186411";
        public const string ValueListDomainPreset = "e38f571c-4f19-4eee-ad25-a765f6da41e4";
        public const string ValueListBoundaryType = "226aba15-a319-4814-a8e6-fd3774ed377d";
        public const string ValueListThermalMode = "b924d8d2-6bbc-4887-a2a6-e9dfce5cc68d";
        public const string ValueListOpeningType = "c61d43ff-e321-45c7-97f8-25e8dc8fe9d7";
        public const string ValueListFieldName = "adbb4b94-b21a-4491-801f-7a2dd7149216";
        public const string ValueListLegendPreset = "51e8e069-a2b8-4a81-85de-640567fb554b";
        public const string ValueListComfortCriterion = "3972824a-d1a1-4fed-8467-947e5aa0fd50";
        public const string ValueListTemplate = "735c3e29-b8c5-4b36-8c14-03068219a542";

        // ---- Custom parameters (Goo wrappers) -------------------------------
        public const string ParamAeroDomain = "1d55a0c3-7859-404b-afaf-78041225e9ae";
        public const string ParamBoundaryCondition = "01a6ff25-56bf-492b-9c4d-a64e3ff7c0eb";
        public const string ParamMeshHandle = "762c02ce-7e3a-46c4-9e40-c7e0179833a0";
        public const string ParamSolverConfig = "1d6e92d5-c211-4d7b-8b6b-2f2e57b61c1a";
        public const string ParamRunConfig = "b400182e-e0b7-4526-a565-017aa79ea404";
        public const string ParamCaseHandle = "4ff1efd3-79d5-4bda-9d65-392ca5859dee";
        public const string ParamFieldResult = "72344e07-2def-4e05-983c-c42987609f0d";
        public const string ParamAeroSettings = "95574cbd-eb9d-453b-8ce4-debca29cf106";
        public const string ParamResiduals = "5873efc9-cf11-4b38-869e-8c87ae835331";

        /// <summary>Convenience converter for component <c>ComponentGuid</c> overrides.</summary>
        public static Guid Parse(string value) => new Guid(value);
    }
}
