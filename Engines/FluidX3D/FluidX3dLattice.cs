using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// The Cartesian grid a FluidX3D case runs on, and how it sits in the model.
    ///
    /// FluidX3D indexes cells from an origin along its own axes and knows nothing about
    /// where the model is. Everything that crosses that boundary - the geometry going in as
    /// an STL, the sample points coming back out of a VTK - has to be mapped through the
    /// same placement, so the placement is derived once here from the domain and then
    /// reproduced identically by whoever needs it.
    ///
    /// When the domain carries a wind-aligned frame the lattice adopts it, which keeps the
    /// inflow square to a grid face. The cost is that the geometry is staircased differently
    /// for each wind direction; the alternative, an axis-aligned grid around a rotated
    /// tunnel, wastes most of the cells on air that is never in the tunnel.
    /// </summary>
    internal sealed class FluidX3dLattice
    {
        private FluidX3dLattice() { }

        public int Nx { get; private set; }
        public int Ny { get; private set; }
        public int Nz { get; private set; }

        /// <summary>Cell size in model units (metres).</summary>
        public double Dx { get; private set; }

        /// <summary>Model-space position of the low corner of cell (0,0,0).</summary>
        public Point3d Origin { get; private set; }

        public Vector3d AxisX { get; private set; }
        public Vector3d AxisY { get; private set; }
        public Vector3d AxisZ { get; private set; }

        /// <summary>Unit flow direction expressed in lattice axes. Horizontal by construction.</summary>
        public Vector3d FlowLattice { get; private set; }

        /// <summary>
        /// Height of the lattice floor above the ground plane, in metres. Usually zero, but
        /// a terrain domain can start below grade and the inflow profile is a function of
        /// height above ground, not of cell index.
        /// </summary>
        public double GroundOffset { get; private set; }

        public long CellCount => (long)Nx * Ny * Nz;

        public double LengthX => Nx * Dx;
        public double LengthY => Ny * Dx;
        public double LengthZ => Nz * Dx;

        /// <summary>
        /// Device memory a case of this size occupies, in bytes.
        ///
        /// Per cell in single precision: 19 D3Q19 distribution functions, density, three
        /// velocity components and a flag byte. The distributions dominate, which is why a
        /// lattice code's cost is fixed the moment the cell size is chosen.
        /// </summary>
        public const int BytesPerCell = 19 * 4 + 4 + 3 * 4 + 1;

        public double EstimatedMemoryBytes => (double)CellCount * BytesPerCell;

        /// <summary>
        /// Lay a grid of the given cell size over the domain, aligned to the domain's frame
        /// when it has one.
        /// </summary>
        public static FluidX3dLattice Create(AeroDomain domain, Vector3d flowWorld, double cellSize)
        {
            var lattice = new FluidX3dLattice { Dx = Math.Max(cellSize, 1e-6) };

            double lengthX, lengthY, lengthZ;

            if (domain != null && domain.IsOriented)
            {
                var frame = domain.Frame.Value;
                var ex = domain.LocalExtents[0];
                var ey = domain.LocalExtents[1];
                var ez = domain.LocalExtents[2];

                lattice.AxisX = frame.XAxis;
                lattice.AxisY = frame.YAxis;
                lattice.AxisZ = frame.ZAxis;

                lattice.Origin = frame.Origin
                                 + frame.XAxis * ex.T0
                                 + frame.YAxis * ey.T0
                                 + frame.ZAxis * ez.T0;

                lengthX = ex.Length;
                lengthY = ey.Length;
                lengthZ = ez.Length;
            }
            else
            {
                var bounds = domain?.Bounds ?? BoundingBox.Unset;
                if (!bounds.IsValid)
                    bounds = new BoundingBox(new Point3d(0, 0, 0), new Point3d(100, 100, 50));

                lattice.AxisX = Vector3d.XAxis;
                lattice.AxisY = Vector3d.YAxis;
                lattice.AxisZ = Vector3d.ZAxis;
                lattice.Origin = bounds.Min;

                lengthX = bounds.Max.X - bounds.Min.X;
                lengthY = bounds.Max.Y - bounds.Min.Y;
                lengthZ = bounds.Max.Z - bounds.Min.Z;
            }

            lattice.Nx = CellsAcross(lengthX, lattice.Dx);
            lattice.Ny = CellsAcross(lengthY, lattice.Dx);
            lattice.Nz = CellsAcross(lengthZ, lattice.Dx);

            var groundZ = domain?.GroundPlane.Origin.Z ?? 0.0;
            lattice.GroundOffset = lattice.Origin.Z - groundZ;

            lattice.FlowLattice = ToLatticeDirection(lattice, flowWorld);

            return lattice;
        }

        private static int CellsAcross(double length, double cell)
            => Math.Max(1, (int)Math.Ceiling(length / cell));

        /// <summary>
        /// The flow direction as the lattice sees it, flattened to horizontal and
        /// normalized. Falls back to +X, the face the resolver treats as the inlet on an
        /// aligned domain, when the direction is degenerate.
        /// </summary>
        private static Vector3d ToLatticeDirection(FluidX3dLattice lattice, Vector3d flowWorld)
        {
            var direction = new Vector3d(
                flowWorld * lattice.AxisX,
                flowWorld * lattice.AxisY,
                0.0);

            return GeometryMath.Normalized(direction, Vector3d.XAxis);
        }

        /// <summary>Model-space centre of a cell.</summary>
        public Point3d CellCentre(int x, int y, int z)
            => LatticeToWorld(x + 0.5, y + 0.5, z + 0.5);

        /// <summary>Model-space point at a fractional cell coordinate.</summary>
        public Point3d LatticeToWorld(double x, double y, double z)
            => Origin + AxisX * (x * Dx) + AxisY * (y * Dx) + AxisZ * (z * Dx);

        /// <summary>A model-space point in fractional cell coordinates.</summary>
        public void WorldToLattice(Point3d world, out double x, out double y, out double z)
        {
            var d = world - Origin;
            x = (d * AxisX) / Dx;
            y = (d * AxisY) / Dx;
            z = (d * AxisZ) / Dx;
        }

        /// <summary>A lattice-space vector back in model space.</summary>
        public Vector3d LatticeToWorldVector(double x, double y, double z)
            => AxisX * x + AxisY * y + AxisZ * z;

        /// <summary>Height above the ground plane of the centre of the given cell row.</summary>
        public double HeightAboveGround(int z) => GroundOffset + (z + 0.5) * Dx;

        /// <summary>
        /// Model space to lattice units, for baking the geometry into the grid's coordinate
        /// system before it is written out.
        ///
        /// Built by hand rather than through <c>Transform.ChangeBasis</c> because the same
        /// arithmetic has to run in the headless test harness, where RhinoCommon's native
        /// geometry library is not loaded.
        /// </summary>
        public Transform WorldToLatticeTransform()
        {
            var t = Transform.Identity;
            var scale = 1.0 / Dx;
            var o = new Vector3d(Origin.X, Origin.Y, Origin.Z);

            t.M00 = AxisX.X * scale; t.M01 = AxisX.Y * scale; t.M02 = AxisX.Z * scale; t.M03 = -(AxisX * o) * scale;
            t.M10 = AxisY.X * scale; t.M11 = AxisY.Y * scale; t.M12 = AxisY.Z * scale; t.M13 = -(AxisY * o) * scale;
            t.M20 = AxisZ.X * scale; t.M21 = AxisZ.Y * scale; t.M22 = AxisZ.Z * scale; t.M23 = -(AxisZ * o) * scale;

            return t;
        }

        public override string ToString()
            => $"FluidX3dLattice({Nx}x{Ny}x{Nz}, dx {Dx:0.###} m)";

        // ---- persistence -------------------------------------------------------

        internal void Write(IDictionary<string, string> into)
        {
            into["nx"] = Nx.ToString(CultureInfo.InvariantCulture);
            into["ny"] = Ny.ToString(CultureInfo.InvariantCulture);
            into["nz"] = Nz.ToString(CultureInfo.InvariantCulture);
            into["dx"] = R(Dx);
            into["origin"] = $"{R(Origin.X)} {R(Origin.Y)} {R(Origin.Z)}";
            into["axisX"] = $"{R(AxisX.X)} {R(AxisX.Y)} {R(AxisX.Z)}";
            into["axisY"] = $"{R(AxisY.X)} {R(AxisY.Y)} {R(AxisY.Z)}";
            into["axisZ"] = $"{R(AxisZ.X)} {R(AxisZ.Y)} {R(AxisZ.Z)}";
            into["flow"] = $"{R(FlowLattice.X)} {R(FlowLattice.Y)} {R(FlowLattice.Z)}";
            into["groundOffset"] = R(GroundOffset);
        }

        internal static FluidX3dLattice Read(IDictionary<string, string> from)
        {
            var lattice = new FluidX3dLattice
            {
                Nx = (int)Num(from, "nx", 1),
                Ny = (int)Num(from, "ny", 1),
                Nz = (int)Num(from, "nz", 1),
                Dx = Num(from, "dx", 1.0),
                GroundOffset = Num(from, "groundOffset", 0.0),
            };

            var origin = Triple(from, "origin");
            lattice.Origin = new Point3d(origin[0], origin[1], origin[2]);

            var ax = Triple(from, "axisX");
            var ay = Triple(from, "axisY");
            var az = Triple(from, "axisZ");
            var flow = Triple(from, "flow");

            lattice.AxisX = new Vector3d(ax[0], ax[1], ax[2]);
            lattice.AxisY = new Vector3d(ay[0], ay[1], ay[2]);
            lattice.AxisZ = new Vector3d(az[0], az[1], az[2]);
            lattice.FlowLattice = new Vector3d(flow[0], flow[1], flow[2]);

            return lattice;
        }

        private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static double Num(IDictionary<string, string> from, string key, double fallback)
            => from.TryGetValue(key, out var raw) &&
               double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? v
                : fallback;

        private static double[] Triple(IDictionary<string, string> from, string key)
        {
            var result = new double[3];
            if (!from.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
                return result;

            var parts = raw.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < 3 && i < parts.Length; i++)
                double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]);

            return result;
        }
    }

    /// <summary>
    /// What a generated FluidX3D case is, written next to it on disk.
    ///
    /// Results come back as raw cell arrays with no idea where they are in the model, and
    /// the component that reads them only holds a <see cref="CaseHandle"/> - a directory.
    /// Everything needed to interpret the output therefore has to survive in that directory
    /// rather than in the memory of the component that started the run.
    /// </summary>
    internal sealed class FluidX3dCaseMetadata
    {
        public const string FileName = "aerogh-case.ini";

        public FluidX3dLattice Lattice { get; set; }

        /// <summary>Physical seconds per lattice time step.</summary>
        public double Dt { get; set; }

        public long StepCount { get; set; }

        /// <summary>Time steps between VTK exports.</summary>
        public long SnapshotInterval { get; set; }

        public double PhysicalDuration { get; set; }

        /// <summary>Fraction of the run discarded before averaging starts.</summary>
        public double WashoutFraction { get; set; } = 0.5;

        /// <summary>Reference speed the units were anchored to, m/s.</summary>
        public double ReferenceSpeed { get; set; }

        /// <summary>
        /// Air density in kg/m^3. Exported densities are expressed in it, so it is the
        /// baseline the pressure fluctuation is measured against on the way back.
        /// </summary>
        public double ReferenceDensity { get; set; } = 1.225;

        /// <summary>
        /// Identifies the generated sources. A run whose fingerprint matches the binary
        /// already sitting in the case directory skips the compile entirely, which is the
        /// difference between re-running a definition in seconds and in minutes.
        /// </summary>
        public string Fingerprint { get; set; }

        /// <summary>Physical time at which the averaging window opens.</summary>
        public double AveragingStart => PhysicalDuration * Math.Min(Math.Max(WashoutFraction, 0.0), 0.95);

        /// <summary>Physical seconds elapsed after a number of lattice steps.</summary>
        public double TimeAt(long step) => Dt > 0 ? step * Dt : step;

        public void Save(string caseDirectory)
        {
            var values = new Dictionary<string, string>();
            Lattice?.Write(values);

            values["dt"] = Fmt(Dt);
            values["steps"] = StepCount.ToString(CultureInfo.InvariantCulture);
            values["snapshotInterval"] = SnapshotInterval.ToString(CultureInfo.InvariantCulture);
            values["duration"] = Fmt(PhysicalDuration);
            values["washout"] = Fmt(WashoutFraction);
            values["referenceSpeed"] = Fmt(ReferenceSpeed);
            values["referenceDensity"] = Fmt(ReferenceDensity);
            values["fingerprint"] = Fingerprint ?? string.Empty;

            var sb = new StringBuilder();
            sb.AppendLine("# AeroGH FluidX3D case metadata. Generated; edits are overwritten on the next emit.");
            foreach (var kv in values)
                sb.Append(kv.Key).Append(" = ").AppendLine(kv.Value);

            Directory.CreateDirectory(caseDirectory);
            File.WriteAllText(Path.Combine(caseDirectory, FileName), sb.ToString());
        }

        public static FluidX3dCaseMetadata Load(string caseDirectory)
        {
            var path = Path.Combine(caseDirectory ?? ".", FileName);
            if (!File.Exists(path))
                return null;

            var values = new Dictionary<string, string>();
            foreach (var line in File.ReadAllLines(path))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#') continue;

                var split = trimmed.IndexOf('=');
                if (split <= 0) continue;

                values[trimmed.Substring(0, split).Trim()] = trimmed.Substring(split + 1).Trim();
            }

            return new FluidX3dCaseMetadata
            {
                Lattice = FluidX3dLattice.Read(values),
                Dt = Parse(values, "dt"),
                StepCount = (long)Parse(values, "steps"),
                SnapshotInterval = (long)Parse(values, "snapshotInterval"),
                PhysicalDuration = Parse(values, "duration"),
                WashoutFraction = values.ContainsKey("washout") ? Parse(values, "washout") : 0.5,
                ReferenceSpeed = Parse(values, "referenceSpeed"),
                ReferenceDensity = values.ContainsKey("referenceDensity") ? Parse(values, "referenceDensity") : 1.225,
                Fingerprint = values.TryGetValue("fingerprint", out var f) ? f : null,
            };
        }

        private static string Fmt(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        private static double Parse(IDictionary<string, string> values, string key)
            => values.TryGetValue(key, out var raw) &&
               double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? v
                : 0.0;
    }
}
