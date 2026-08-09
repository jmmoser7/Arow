using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Lays down the case folder the FluidX3D bridge consumes: one flat config file, the
    /// binary STL of the scene, and the folders frames are streamed through. Everything
    /// the engine needs is on disk, so the executable stays a plain child process with no
    /// AeroGH-specific command line.
    /// </summary>
    internal static class FluidX3dCaseWriter
    {
        public const string CaseFileName = "case.cfg";
        public const string StopFileName = "stop.txt";
        public const string LiveDirectoryName = "live";
        public const string ExportDirectoryName = "export";
        public const string BridgeDirectoryName = "aerogh";
        public const string BridgeFileName = "setup.cpp";

        public const double AirKinematicViscosity = 1.5e-5;
        public const double AirDensity = 1.225;

        /// <summary>
        /// Free-stream lattice velocity. LBM stays accurate and stable well below the
        /// lattice speed of sound (1/sqrt(3)); 0.075 is the usual wind-tunnel compromise
        /// between time-step size and compressibility error.
        /// </summary>
        public const double LatticeVelocity = 0.075;

        public static string LiveDirectory(string caseDirectory)
            => Path.Combine(caseDirectory, LiveDirectoryName);

        public static string ExportDirectory(string caseDirectory)
            => Path.Combine(caseDirectory, ExportDirectoryName);

        public static string StopFile(string caseDirectory)
            => Path.Combine(caseDirectory, StopFileName);

        public sealed class InflowSpec
        {
            public Vector3d Velocity { get; set; }
            public bool IsAtmosphericProfile { get; set; }
            public double ReferenceHeight { get; set; } = 10.0;
            public double RoughnessZ0 { get; set; } = 0.03;
            public string Description { get; set; }
        }

        public static void EnsureLayout(string caseDirectory)
        {
            Directory.CreateDirectory(caseDirectory);
            Directory.CreateDirectory(LiveDirectory(caseDirectory));
            Directory.CreateDirectory(ExportDirectory(caseDirectory));
        }

        public static void WriteCaseConfig(
            string caseDirectory,
            string caseName,
            FluidX3dLatticePlan plan,
            InflowSpec inflow,
            SolverConfig solver,
            RunConfig run,
            TransientOptions options)
        {
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));

            EnsureLayout(caseDirectory);

            options = options ?? new TransientOptions();
            run = run ?? new RunConfig();
            solver = solver ?? new SolverConfig();

            var stride = options.Downsample > 0
                ? options.Downsample
                : plan.DownsampleFor(options.MaxPreviewCells);

            var intervalMs = options.TargetFrameRateHz > 0
                ? 1000.0 / options.TargetFrameRateHz
                : 125.0;

            var endTime = run.EndTime ?? 0.0;
            var maxSteps = endTime > 0 ? 0 : Math.Max(0, run.MaxIterations);

            var cfg = new FluidX3dConfig()
                .Set("case_version", 1)
                .Set("name", Sanitize(caseName))
                .Set("study", solver.Study.ToString())

                .Set("resolution_x", plan.Nx)
                .Set("resolution_y", plan.Ny)
                .Set("resolution_z", plan.Nz)
                .Set("cell_size", plan.CellSize)
                .Set("domain_min_x", plan.Domain.Min.X)
                .Set("domain_min_y", plan.Domain.Min.Y)
                .Set("domain_min_z", plan.Domain.Min.Z)

                .Set("velocity_x", inflow.Velocity.X)
                .Set("velocity_y", inflow.Velocity.Y)
                .Set("velocity_z", inflow.Velocity.Z)
                .Set("inflow_profile", inflow.IsAtmosphericProfile ? 1 : 0)
                .Set("reference_height", inflow.ReferenceHeight)
                .Set("roughness_z0", inflow.RoughnessZ0)
                .Set("kinematic_viscosity", AirKinematicViscosity)
                .Set("air_density", AirDensity)
                .Set("ground_solid", true)
                .Set("lattice_velocity", LatticeVelocity)

                .Set("end_time", endTime)
                .Set("max_steps", maxSteps)
                .Set("stop_file", StopFileName)

                .Set("live_enabled", options.LivePreview)
                .Set("live_interval_ms", Math.Round(intervalMs, 3))
                .Set("live_downsample", stride)
                .Set("live_keep", 4)
                .Set("live_solid", options.IncludeSolidMask)
                .Set("live_pressure", options.ExportPressure)
                .Set("live_dir", LiveDirectoryName)

                .Set("geometry", FluidX3dGeometry.StlFileName);

            cfg.Write(Path.Combine(caseDirectory, CaseFileName));
        }

        /// <summary>
        /// Derive the free-stream vector from the boundary conditions on the canvas.
        /// The first inflow patch wins; a case with no inflow at all is a setup error
        /// rather than something to silently default.
        /// </summary>
        public static InflowSpec ResolveInflow(IReadOnlyList<BoundaryCondition> boundaries)
        {
            var inflow = (boundaries ?? Array.Empty<BoundaryCondition>())
                .FirstOrDefault(bc => bc != null &&
                    (bc.Kind == BoundaryKind.AblInflow || bc.Kind == BoundaryKind.UniformInflow));

            if (inflow == null)
                return null;

            var direction = inflow.Direction.HasValue && inflow.Direction.Value.Length > 1e-9
                ? inflow.Direction.Value
                : MeteorologicalDirection(inflow.DirectionDegrees);

            direction.Unitize();
            var speed = Math.Max(inflow.ReferenceSpeed, 0.01);

            return new InflowSpec
            {
                Velocity = direction * speed,
                IsAtmosphericProfile = inflow.Kind == BoundaryKind.AblInflow,
                ReferenceHeight = Math.Max(inflow.ReferenceHeight, 1.0),
                RoughnessZ0 = Math.Max(inflow.RoughnessZ0, 1e-4),
                Description = inflow.Kind == BoundaryKind.AblInflow
                    ? $"ABL log-law inflow, {speed:0.##} m/s at {inflow.ReferenceHeight:0.#} m (z0 {inflow.RoughnessZ0:0.###} m)"
                    : $"Uniform inflow, {speed:0.##} m/s",
            };
        }

        /// <summary>Meteorological convention: 0 degrees is wind coming from the north.</summary>
        private static Vector3d MeteorologicalDirection(double degrees)
        {
            var rad = degrees * Math.PI / 180.0;
            var v = new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0.0);
            if (!v.Unitize()) v = -Vector3d.YAxis;
            return v;
        }

        // ---- bridge source + docs -------------------------------------------

        private const string BridgeResourceName = "AeroGH.Engines.FluidX3D.Resources.aerogh_setup.cpp";

        /// <summary>The C++ bridge source, embedded so a .gha alone is enough to set FluidX3D up.</summary>
        public static string ReadBridgeSource()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var stream = assembly.GetManifestResourceStream(BridgeResourceName))
            {
                if (stream == null)
                    return null;
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
        }

        /// <summary>
        /// Copy the bridge source and a short how-to next to the case, so the file the
        /// user must compile is always the one this build of AeroGH expects.
        /// </summary>
        public static string WriteBridgeSource(string targetDirectory)
        {
            var source = ReadBridgeSource();
            if (string.IsNullOrEmpty(source))
                return null;

            Directory.CreateDirectory(targetDirectory);
            var path = Path.Combine(targetDirectory, BridgeFileName);
            File.WriteAllText(path, source, new UTF8Encoding(false));
            return path;
        }

        public static void WriteCaseReadme(string caseDirectory, FluidX3dLatticePlan plan, InflowSpec inflow)
        {
            var sb = new StringBuilder();
            sb.AppendLine("AeroGH FluidX3D case");
            sb.AppendLine("====================");
            sb.AppendLine();
            sb.AppendLine("  case.cfg        run configuration read by the AeroGH bridge (setup.cpp)");
            sb.AppendLine("  lattice.cfg     grid AeroGH planned for this case");
            sb.AppendLine("  geometry.stl    scene geometry in model units, binary STL");
            sb.AppendLine("  live/           frames streamed while solving; AeroGH consumes and deletes them");
            sb.AppendLine("  export/         final.afx and summary.txt written when the run ends");
            sb.AppendLine("  stop.txt        create this file to ask a running solve to stop cleanly");
            sb.AppendLine("  aerogh/setup.cpp  the bridge source this build of AeroGH expects");
            sb.AppendLine();

            if (plan != null)
            {
                sb.AppendLine($"Lattice   {plan.Nx} x {plan.Ny} x {plan.Nz} = {plan.CellCount:N0} cells");
                sb.AppendLine($"Cell size {plan.CellSize:0.###} m");
                sb.AppendLine($"Domain    {Format(plan.Domain.Min)} to {Format(plan.Domain.Max)}");
                sb.AppendLine($"VRAM      ~{plan.EstimatedVramMb:N0} MB (D3Q19, FP16S)");
            }

            if (inflow != null)
                sb.AppendLine($"Inflow    {inflow.Description}");

            sb.AppendLine();
            sb.AppendLine("Run it outside Grasshopper with:");
            sb.AppendLine("  AEROGH_CASE=\"<this folder>\" /path/to/FluidX3D");

            File.WriteAllText(Path.Combine(caseDirectory, "README.txt"), sb.ToString(), new UTF8Encoding(false));
        }

        private static string Format(Point3d p) => $"({p.X:0.##}, {p.Y:0.##}, {p.Z:0.##})";

        private static string Sanitize(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "case";

            var cleaned = new string(value.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
            return string.IsNullOrEmpty(cleaned) ? "case" : cleaned;
        }
    }
}
