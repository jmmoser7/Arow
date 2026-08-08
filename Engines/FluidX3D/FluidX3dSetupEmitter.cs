using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Engines.Common;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Writes a FluidX3D case: a binary STL of the geometry in lattice coordinates, a
    /// generated <c>main_setup()</c>, and the feature header that has to be compiled with it.
    ///
    /// FluidX3D has no case format. Its setup is a C++ function that constructs the lattice,
    /// voxelizes geometry into it, walks every cell assigning flags and velocities, and runs
    /// the loop - so emitting a case means generating that function. The parameters are
    /// baked into the source rather than read from a file at startup, which costs a compile
    /// whenever a number changes but keeps the generated code readable, and readable matters
    /// here: it is the only place a user can see what the engine was actually told to do.
    /// </summary>
    internal sealed class FluidX3dSetupEmitter : ICaseEmitter
    {
        public const string GeometryFileName = "geometry.stl";
        public const string SetupFileName = "setup.cpp";
        public const string DefinesFileName = "defines.hpp";

        /// <summary>
        /// Ceiling on the exported VTK volume. Every snapshot is the whole velocity field,
        /// so a long average of a large lattice will fill a disk without this.
        /// </summary>
        private const double MaxExportBytes = 8.0 * 1024 * 1024 * 1024;

        private readonly FluidX3dToolchain _toolchain;

        public FluidX3dSetupEmitter(FluidX3dToolchain toolchain)
        {
            _toolchain = toolchain;
        }

        public CaseArtifacts Emit(
            CaseIntent intent,
            DiscretizationPlan plan,
            BoundaryLayout boundaries,
            string caseDirectory,
            IProgressSink progress)
        {
            Directory.CreateDirectory(caseDirectory);

            var artifacts = new CaseArtifacts { CaseDirectory = caseDirectory };
            if (boundaries != null) artifacts.Warnings.AddRange(boundaries.Unplaced);
            if (plan != null) artifacts.Warnings.AddRange(plan.Warnings);

            var lattice = FluidX3dLattice.Create(
                intent?.Domain, boundaries?.FlowDirection ?? Vector3d.XAxis, plan.BackgroundCellSize);

            progress?.Report(0.05, "Writing geometry for voxelization...");
            WriteGeometry(intent, lattice, caseDirectory, artifacts);

            progress?.Report(0.15, "Generating FluidX3D setup...");

            var metadata = BuildMetadata(intent, plan, lattice, artifacts, out var exports);
            var setupSource = GenerateSetup(intent, boundaries, lattice, metadata, exports);

            var definesSet = FluidX3dDefinesPatcher.Choose(intent);
            var definesSource = FluidX3dDefinesPatcher.Patch(ReadUpstreamDefines(), definesSet);

            File.WriteAllText(Path.Combine(caseDirectory, SetupFileName), setupSource);
            File.WriteAllText(Path.Combine(caseDirectory, DefinesFileName), definesSource);

            artifacts.Files.Add(SetupFileName);
            artifacts.Files.Add(DefinesFileName);

            metadata.Fingerprint = FluidX3dDefinesPatcher.Fingerprint(setupSource, definesSource);
            metadata.Save(caseDirectory);
            artifacts.Files.Add(FluidX3dCaseMetadata.FileName);

            artifacts.Fingerprint = metadata.Fingerprint;

            return artifacts;
        }

        // ---- geometry ----------------------------------------------------------

        /// <summary>
        /// The geometry goes out already in lattice coordinates, so the voxelizer can take
        /// it at face value. FluidX3D's convenience loader would otherwise rescale the mesh
        /// to fit the box, which would silently resize the buildings.
        /// </summary>
        private static void WriteGeometry(
            CaseIntent intent, FluidX3dLattice lattice, string caseDirectory, CaseArtifacts artifacts)
        {
            var mesh = StlWriter.Triangulate(intent?.Geometry);
            if (mesh == null)
            {
                artifacts.Warnings.Add(
                    "No geometry was supplied, so the run is an empty tunnel. Connect the buildings " +
                    "to the simulation component.");
                return;
            }

            if (!mesh.IsClosed)
            {
                artifacts.Warnings.Add(
                    "The geometry is not watertight. A voxelizer decides what is inside a surface by " +
                    "counting crossings, so open surfaces can come out solid-filled or hollow. Close the " +
                    "geometry, or expect artefacts around the gaps.");
            }

            mesh.Transform(lattice.WorldToLatticeTransform());
            StlWriter.WriteBinary(Path.Combine(caseDirectory, GeometryFileName), mesh);
            artifacts.Files.Add(GeometryFileName);
        }

        // ---- run length and exports --------------------------------------------

        /// <summary>What gets written to VTK during the run.</summary>
        private sealed class ExportPlan
        {
            public bool Velocity = true;
            public bool Density;
            public bool Temperature;

            /// <summary>Bytes one snapshot of every exported field occupies.</summary>
            public double BytesPerSnapshot(long cells)
            {
                var perCell = 0;
                if (Velocity) perCell += 3 * 4;
                if (Density) perCell += 4;
                if (Temperature) perCell += 4;
                return (double)cells * perCell;
            }
        }

        private FluidX3dCaseMetadata BuildMetadata(
            CaseIntent intent,
            DiscretizationPlan plan,
            FluidX3dLattice lattice,
            CaseArtifacts artifacts,
            out ExportPlan exports)
        {
            var study = intent?.Study ?? new StudyIntent();
            var requested = intent?.Output?.Fields ?? new List<CanonicalField>();

            exports = new ExportPlan
            {
                Velocity = requested.Count == 0 || requested.Contains(CanonicalField.Velocity),
                Density = requested.Contains(CanonicalField.PressureGauge) ||
                          requested.Contains(CanonicalField.Density),
                Temperature = requested.Contains(CanonicalField.Temperature) &&
                              FluidX3dDefinesPatcher.Choose(intent).IsEnabled("TEMPERATURE"),
            };

            var steps = Math.Max(plan?.StepCount ?? 0, 1);
            var snapshots = ResolveSnapshotCount(intent, study, lattice, exports, steps, artifacts);

            return new FluidX3dCaseMetadata
            {
                Lattice = lattice,
                Dt = plan?.Scaling?.Dt ?? 0.0,
                StepCount = steps,
                SnapshotInterval = Math.Max(1, steps / snapshots),
                PhysicalDuration = plan?.PhysicalDuration ?? 0.0,
                WashoutFraction = study.WashoutFraction,
                ReferenceSpeed = intent?.ReferenceSpeed() ?? 0.0,
                ReferenceDensity = intent?.Fluid?.Density ?? 1.225,
            };
        }

        /// <summary>
        /// How many snapshots the run leaves behind.
        ///
        /// A steady answer from a transient engine is a mean, and a mean of one frame is a
        /// snapshot with a misleading name, so the averaging path insists on enough frames
        /// to be worth the word. That runs straight into how large a full velocity field is,
        /// hence the export budget: fewer, more widely spaced frames beat filling the disk.
        /// </summary>
        private static int ResolveSnapshotCount(
            CaseIntent intent,
            StudyIntent study,
            FluidX3dLattice lattice,
            ExportPlan exports,
            long steps,
            CaseArtifacts artifacts)
        {
            var requested = Math.Max(intent?.Output?.SnapshotCount ?? 1, 1);

            if (study.RequiresTimeAveraging)
            {
                // Only the post-washout frames enter the mean, so ask for enough that the
                // window still holds a useful number of them.
                var afterWashout = Math.Max(8, requested);
                requested = Math.Max(requested, (int)Math.Ceiling(afterWashout / Math.Max(1.0 - study.WashoutFraction, 0.05)));
            }

            var perSnapshot = exports.BytesPerSnapshot(lattice.CellCount);
            if (perSnapshot <= 0)
                return requested;

            var affordable = (int)Math.Floor(MaxExportBytes / perSnapshot);
            if (affordable >= requested)
                return requested;

            var granted = Math.Max(affordable, 1);
            artifacts.Warnings.Add(
                $"Each snapshot of this lattice is {perSnapshot / (1024.0 * 1024.0 * 1024.0):0.##} GB, so the run " +
                $"writes {granted} instead of the {requested} it wanted. " +
                (study.RequiresTimeAveraging
                    ? "The time average is taken over fewer frames and is correspondingly noisier."
                    : "Reduce the resolution if more output is needed."));

            return granted;
        }

        // ---- code generation ---------------------------------------------------

        private static string GenerateSetup(
            CaseIntent intent,
            BoundaryLayout boundaries,
            FluidX3dLattice lattice,
            FluidX3dCaseMetadata metadata,
            ExportPlan exports)
        {
            var fluid = intent?.Fluid ?? new FluidProperties();
            var inflow = boundaries?.Inflow ?? intent?.PrimaryInflow();
            var options = FluidX3dOptions.From(intent);

            var referenceSpeed = Math.Max(inflow?.ReferenceSpeed ?? 0.0, 0.1);

            var sb = new StringBuilder();

            sb.AppendLine("// Generated by AeroGH. Regenerated on every solve; edits here are lost.");
            sb.AppendLine($"// Case: {intent?.Name ?? "case"}");
            sb.AppendLine($"// Study: {intent?.Study?.Type} via {intent?.Study?.SteadyStrategy}");
            sb.AppendLine("#include \"setup.hpp\"");
            sb.AppendLine("#include <cstdlib>");
            sb.AppendLine();
            sb.AppendLine("void main_setup() {");
            sb.AppendLine();
            sb.AppendLine("\t// FluidX3D's make.sh launches the binary as soon as it links, which would run");
            sb.AppendLine("\t// the case inside the source tree. AeroGH sets this during the build so that");
            sb.AppendLine("\t// launch returns immediately and the run happens later, from the case folder,");
            sb.AppendLine("\t// where the geometry and the export directory are.");
            sb.AppendLine("\tif(std::getenv(\"AEROGH_COMPILE_ONLY\")!=nullptr) { println(\"AeroGH: compiled.\"); return; }");

            AppendResolution(sb, lattice);
            AppendUnits(sb, lattice, fluid, referenceSpeed, options);
            AppendGeometry(sb, intent);
            AppendInitialAndBoundaryConditions(sb, lattice, inflow, referenceSpeed);
            AppendRunLoop(sb, metadata, exports);

            sb.AppendLine("}");

            return sb.ToString();
        }

        private static void AppendResolution(StringBuilder sb, FluidX3dLattice lattice)
        {
            sb.AppendLine();
            sb.AppendLine("\t// ---- resolution ----------------------------------------------------");
            sb.AppendLine($"\tconst uint Nx = {lattice.Nx}u, Ny = {lattice.Ny}u, Nz = {lattice.Nz}u;");
            sb.AppendLine($"\tconst float si_dx = {F(lattice.Dx)}; // metres per cell");
            sb.AppendLine($"\tconst float si_ground = {F(lattice.GroundOffset)}; // lattice floor above ground plane, m");
        }

        /// <summary>
        /// Anchor lattice units to SI.
        ///
        /// The lattice is dimensionless: what makes it model this case rather than any other
        /// geometrically similar one is this conversion. Anchoring length on the streamwise
        /// span and velocity on the inflow makes the Reynolds number carry across, which is
        /// the only thing that has to be preserved.
        /// </summary>
        private static void AppendUnits(
            StringBuilder sb,
            FluidX3dLattice lattice,
            FluidProperties fluid,
            double referenceSpeed,
            FluidX3dOptions options)
        {
            sb.AppendLine();
            sb.AppendLine("\t// ---- unit system ---------------------------------------------------");
            sb.AppendLine($"\tconst float si_u = {F(referenceSpeed)}; // reference speed, m/s");
            sb.AppendLine($"\tconst float si_nu = {F(fluid.KinematicViscosity)}; // kinematic viscosity, m^2/s");
            sb.AppendLine($"\tconst float si_rho = {F(fluid.Density)}; // density, kg/m^3");
            sb.AppendLine($"\tconst float lbm_u = {F(options.TargetLatticeVelocity)}; // reference speed in lattice units");
            sb.AppendLine("\tunits.set_m_kg_s((float)Nx, lbm_u, 1.0f, (float)Nx*si_dx, si_u, si_rho);");
            sb.AppendLine("\tconst float lbm_nu = units.nu(si_nu);");
            sb.AppendLine();
            sb.AppendLine("\tLBM lbm(Nx, Ny, Nz, lbm_nu);");
        }

        private static void AppendGeometry(StringBuilder sb, CaseIntent intent)
        {
            sb.AppendLine();
            sb.AppendLine("\t// ---- geometry ------------------------------------------------------");

            if (intent?.Geometry == null || intent.Geometry.Count == 0)
            {
                sb.AppendLine("\t// No geometry was supplied: this is an empty tunnel.");
                return;
            }

            sb.AppendLine("\t// Already in lattice coordinates, so it is read at scale 1 and voxelized");
            sb.AppendLine("\t// where it lies rather than through the auto-fitting loader.");
            sb.AppendLine($"\tMesh* geometry = read_stl(get_exe_path()+\"{GeometryFileName}\", 1.0f);");
            sb.AppendLine("\tlbm.voxelize_mesh_on_device(geometry, TYPE_S);");
        }

        /// <summary>
        /// Every cell is initialized to the undisturbed inflow profile, then the box sides
        /// are pinned to it as equilibrium boundaries and the floor is made solid.
        ///
        /// Pinning the downstream and lateral faces to the free stream is the standard
        /// external-aerodynamics arrangement for this method: it is a fixed-velocity
        /// boundary rather than the zero-gradient outlet a finite-volume code would use, so
        /// the geometry has to sit far enough from those faces that the flow has recovered
        /// by the time it reaches them. The domain padding rules already ensure that.
        /// </summary>
        private static void AppendInitialAndBoundaryConditions(
            StringBuilder sb,
            FluidX3dLattice lattice,
            BoundaryCondition inflow,
            double referenceSpeed)
        {
            var isAbl = inflow != null && inflow.Kind == BoundaryKind.AblInflow;

            sb.AppendLine();
            sb.AppendLine("\t// ---- inflow profile ------------------------------------------------");
            sb.AppendLine($"\tconst float flow_x = {F(lattice.FlowLattice.X)}, flow_y = {F(lattice.FlowLattice.Y)};");

            string speedExpression;
            if (isAbl)
            {
                var z0 = Math.Max(inflow.RoughnessZ0, 1e-4);
                var uStar = AblProfile.FrictionVelocity(inflow);

                sb.AppendLine($"\tconst float si_z0 = {F(z0)}; // aerodynamic roughness length, m");
                sb.AppendLine($"\tconst float si_ustar = {F(uStar)}; // friction velocity, m/s");
                speedExpression =
                    "si_z<=si_z0 ? 0.0f : si_ustar/0.4f*log(si_z/si_z0)";
            }
            else
            {
                sb.AppendLine($"\tconst float si_uref = {F(referenceSpeed)}; // uniform inflow speed, m/s");
                speedExpression = "si_uref";
            }

            sb.AppendLine();
            sb.AppendLine("\tparallel_for(lbm.get_N(), [&](ulong n) { uint x=0u, y=0u, z=0u; lbm.coordinates(n, x, y, z);");
            sb.AppendLine("\t\tconst bool solid = (lbm.flags[n]&TYPE_S)!=0u; // set by the voxelizer above");
            sb.AppendLine("\t\tif(!solid) {");
            sb.AppendLine("\t\t\tconst float si_z = si_ground + ((float)z+0.5f)*si_dx;");
            sb.AppendLine($"\t\t\tconst float si_speed = {speedExpression};");
            sb.AppendLine("\t\t\tconst float lbm_speed = units.u(si_speed);");
            sb.AppendLine("\t\t\tlbm.u.x[n] = lbm_speed*flow_x;");
            sb.AppendLine("\t\t\tlbm.u.y[n] = lbm_speed*flow_y;");
            sb.AppendLine("\t\t\tlbm.u.z[n] = 0.0f;");
            sb.AppendLine("\t\t}");
            sb.AppendLine("\t\tif(z==0u) { // ground: no-slip bounce-back");
            sb.AppendLine("\t\t\tlbm.flags[n] = TYPE_S;");
            sb.AppendLine("\t\t\tlbm.u.x[n] = 0.0f; lbm.u.y[n] = 0.0f; lbm.u.z[n] = 0.0f;");
            sb.AppendLine("\t\t} else if(!solid && (x==0u||x==Nx-1u||y==0u||y==Ny-1u||z==Nz-1u)) {");
            sb.AppendLine("\t\t\tlbm.flags[n] = TYPE_E; // holds the free-stream profile");
            sb.AppendLine("\t\t}");
            sb.AppendLine("\t});");
        }

        private static void AppendRunLoop(
            StringBuilder sb, FluidX3dCaseMetadata metadata, ExportPlan exports)
        {
            sb.AppendLine();
            sb.AppendLine("\t// ---- run -----------------------------------------------------------");
            sb.AppendLine(
                $"\t// {Fixed(metadata.PhysicalDuration, "0.##")} s of physical time at " +
                $"{Fixed(metadata.Dt, "0.####e0")} s per step.");
            sb.AppendLine($"\tconst ulong lbm_T = {metadata.StepCount}ull;");
            sb.AppendLine($"\tconst ulong lbm_dT = {metadata.SnapshotInterval}ull;");
            sb.AppendLine();
            sb.AppendLine("\tlbm.run(0u, lbm_T); // upload the initial state without stepping");
            sb.AppendLine("\twhile(lbm.get_t()<lbm_T) {");
            sb.AppendLine("\t\tconst ulong remaining = lbm_T-lbm.get_t();");
            sb.AppendLine("\t\tlbm.run(remaining<lbm_dT ? remaining : lbm_dT, lbm_T);");
            sb.AppendLine();

            AppendMonitor(sb);

            if (exports.Velocity)
                sb.AppendLine("\t\tlbm.u.write_device_to_vtk(); // written in SI, into export/ beside the binary");
            if (exports.Density)
                sb.AppendLine("\t\tlbm.rho.write_device_to_vtk(); // pressure is derived from this");
            if (exports.Temperature)
                sb.AppendLine("\t\tlbm.T.write_device_to_vtk();");

            sb.AppendLine("\t}");
            sb.AppendLine();
            sb.AppendLine("\tprintln(\"AeroGH: run finished at t = \"+to_string(lbm.get_t()));");
        }

        /// <summary>
        /// Print a single number per snapshot that says how far the run still is from
        /// settling.
        ///
        /// A lattice-Boltzmann run has no residual to watch: it does not converge, it
        /// becomes statistically stationary, and the only way to see that from outside is
        /// to track a bulk quantity over time. Computing it here costs one device read and
        /// a strided pass, which is nothing next to writing the snapshot, and it means the
        /// progress reporting is measuring the flow rather than the clock.
        /// </summary>
        private static void AppendMonitor(StringBuilder sb)
        {
            sb.AppendLine("\t\t// Bulk speed, sampled sparsely: the series AeroGH watches for stationarity.");
            sb.AppendLine("\t\tlbm.u.read_from_device();");
            sb.AppendLine("\t\tdouble monitor_sum = 0.0; ulong monitor_count = 0ull;");
            sb.AppendLine("\t\tfor(ulong n=0ull; n<lbm.get_N(); n+=97ull) {");
            sb.AppendLine("\t\t\tif((lbm.flags[n]&TYPE_S)!=0u) continue;");
            sb.AppendLine("\t\t\tconst float ux=lbm.u.x[n], uy=lbm.u.y[n], uz=lbm.u.z[n];");
            sb.AppendLine("\t\t\tmonitor_sum += (double)sqrt(ux*ux+uy*uy+uz*uz);");
            sb.AppendLine("\t\t\tmonitor_count++;");
            sb.AppendLine("\t\t}");
            sb.AppendLine("\t\tconst float monitor_mean = monitor_count>0ull");
            sb.AppendLine("\t\t\t? units.si_u((float)(monitor_sum/(double)monitor_count)) : 0.0f;");
            sb.AppendLine("\t\tprintln(\"AEROGH_MONITOR t=\"+to_string(lbm.get_t())+\" meanU=\"+to_string(monitor_mean));");
            sb.AppendLine();
        }

        // ---- helpers -----------------------------------------------------------

        /// <summary>
        /// The upstream header, as the basis for patching. Missing or unreadable, an empty
        /// string still yields a valid header from the appended options - it just cannot
        /// inherit whatever else the user's checkout had turned on.
        /// </summary>
        private string ReadUpstreamDefines()
        {
            var root = _toolchain?.Runtime?.SourceRoot;
            if (string.IsNullOrEmpty(root)) return string.Empty;

            var path = Path.Combine(root, "src", DefinesFileName);
            try
            {
                return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
            }
            catch (IOException)
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// A C++ float literal. Round-trip formatted so the generated source says exactly
        /// what was computed, and given a decimal point when it lacks one: C++ rejects the
        /// <c>f</c> suffix on an integer-looking mantissa, so "5f" would not compile.
        /// </summary>
        private static string F(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                value = 0.0;

            // A direction that came out of a trigonometric identity carries a component of
            // about 1e-16 where it should carry zero. It makes no difference to the flow and
            // a great deal to whether the generated source can be read.
            if (Math.Abs(value) < 1e-12)
                value = 0.0;

            var text = value.ToString("R", CultureInfo.InvariantCulture);

            if (text.IndexOf('.') < 0 && text.IndexOf('E') < 0 && text.IndexOf('e') < 0)
                text += ".0";

            return text + "f";
        }

        private static string Fixed(double value, string format)
            => value.ToString(format, CultureInfo.InvariantCulture);
    }
}
