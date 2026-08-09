using System;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// One snapshot of a running transient solve, sampled on a uniform Cartesian grid.
    /// Lattice-Boltzmann engines already store their state this way, so a frame is a
    /// (usually downsampled) copy of the solver grid rather than a scattered point cloud.
    /// The regular structure is what makes live viewport work cheap: slicing and particle
    /// advection are index arithmetic plus a trilinear blend instead of a spatial search.
    /// </summary>
    public sealed class TransientFrame
    {
        /// <summary>Solver time-step index this frame was captured at.</summary>
        public int Step { get; set; }

        /// <summary>Simulated time in seconds.</summary>
        public double Time { get; set; }

        public int Nx { get; set; }
        public int Ny { get; set; }
        public int Nz { get; set; }

        /// <summary>Model-space position of sample (0,0,0).</summary>
        public Point3d Origin { get; set; }

        /// <summary>Distance between samples in model units (isotropic).</summary>
        public double Spacing { get; set; } = 1.0;

        /// <summary>Velocity in m/s, interleaved xyz, index <c>3*(i + Nx*(j + Ny*k))</c>.</summary>
        public float[] Velocity { get; set; }

        /// <summary>Optional gauge pressure in Pa, one per sample. Null when the engine did not export it.</summary>
        public float[] Pressure { get; set; }

        /// <summary>Optional solid mask (1 = inside geometry). Null when the engine did not export it.</summary>
        public byte[] Solid { get; set; }

        /// <summary>Peak speed over the frame in m/s (computed by the engine over the full grid).</summary>
        public double MaxSpeed { get; set; }

        /// <summary>Mean fluid speed over the frame in m/s.</summary>
        public double MeanSpeed { get; set; }

        public SolverEngine Engine { get; set; }

        /// <summary>Case directory the frame came from, for provenance.</summary>
        public string CaseDirectory { get; set; }

        public int Count => Nx * Ny * Nz;

        public bool HasData => Velocity != null && Velocity.Length >= 3 * Count && Count > 0;

        public BoundingBox Bounds => new BoundingBox(
            Origin,
            Origin + new Vector3d(
                Math.Max(0, Nx - 1) * Spacing,
                Math.Max(0, Ny - 1) * Spacing,
                Math.Max(0, Nz - 1) * Spacing));

        public int IndexOf(int i, int j, int k) => i + Nx * (j + Ny * k);

        public Point3d PointAt(int i, int j, int k)
            => Origin + new Vector3d(i * Spacing, j * Spacing, k * Spacing);

        public Vector3d VelocityAt(int i, int j, int k)
        {
            var n = 3 * IndexOf(i, j, k);
            return new Vector3d(Velocity[n], Velocity[n + 1], Velocity[n + 2]);
        }

        public bool IsSolid(int i, int j, int k)
            => Solid != null && Solid[IndexOf(i, j, k)] != 0;

        public double PressureAt(int i, int j, int k)
            => Pressure != null ? Pressure[IndexOf(i, j, k)] : 0.0;

        /// <summary>
        /// Trilinearly interpolated velocity at a model-space point. Returns false outside
        /// the frame bounds so callers can retire particles that leave the domain.
        /// </summary>
        public bool TrySampleVelocity(Point3d point, out Vector3d velocity)
        {
            velocity = Vector3d.Zero;
            if (!HasData || Spacing <= 0)
                return false;

            var fx = (point.X - Origin.X) / Spacing;
            var fy = (point.Y - Origin.Y) / Spacing;
            var fz = (point.Z - Origin.Z) / Spacing;

            if (fx < 0 || fy < 0 || fz < 0 || fx > Nx - 1 || fy > Ny - 1 || fz > Nz - 1)
                return false;

            var i0 = ClampIndex((int)Math.Floor(fx), Nx);
            var j0 = ClampIndex((int)Math.Floor(fy), Ny);
            var k0 = ClampIndex((int)Math.Floor(fz), Nz);
            var i1 = ClampIndex(i0 + 1, Nx);
            var j1 = ClampIndex(j0 + 1, Ny);
            var k1 = ClampIndex(k0 + 1, Nz);

            var tx = fx - i0;
            var ty = fy - j0;
            var tz = fz - k0;

            var c00 = Lerp(VelocityAt(i0, j0, k0), VelocityAt(i1, j0, k0), tx);
            var c10 = Lerp(VelocityAt(i0, j1, k0), VelocityAt(i1, j1, k0), tx);
            var c01 = Lerp(VelocityAt(i0, j0, k1), VelocityAt(i1, j0, k1), tx);
            var c11 = Lerp(VelocityAt(i0, j1, k1), VelocityAt(i1, j1, k1), tx);

            velocity = Lerp(Lerp(c00, c10, ty), Lerp(c01, c11, ty), tz);
            return true;
        }

        /// <summary>Speed magnitude at a point, or 0 outside the frame.</summary>
        public double SampleSpeed(Point3d point)
            => TrySampleVelocity(point, out var v) ? v.Length : 0.0;

        /// <summary>True when the point falls inside a sample marked solid (nearest sample).</summary>
        public bool IsInsideSolid(Point3d point)
        {
            if (Solid == null || Spacing <= 0 || Count == 0)
                return false;

            var i = ClampIndex((int)Math.Round((point.X - Origin.X) / Spacing), Nx);
            var j = ClampIndex((int)Math.Round((point.Y - Origin.Y) / Spacing), Ny);
            var k = ClampIndex((int)Math.Round((point.Z - Origin.Z) / Spacing), Nz);
            return IsSolid(i, j, k);
        }

        /// <summary>
        /// Convert to the standard sampled-field type consumed by the Results and
        /// Visualization panels. Solid samples are skipped so downstream colouring is
        /// not dragged towards zero by the interior of buildings.
        /// </summary>
        public FieldResult ToFieldResult(string fieldName = "U")
        {
            var result = new FieldResult
            {
                FieldName = string.IsNullOrWhiteSpace(fieldName) ? "U" : fieldName,
                Kind = FieldKind.Velocity,
                IsVector = true,
                Time = Time,
                Bounds = Bounds,
            };

            if (!HasData)
                return result;

            for (var k = 0; k < Nz; k++)
            {
                for (var j = 0; j < Ny; j++)
                {
                    for (var i = 0; i < Nx; i++)
                    {
                        if (IsSolid(i, j, k))
                            continue;

                        var v = VelocityAt(i, j, k);
                        result.Points.Add(PointAt(i, j, k));
                        result.Vectors.Add(v);
                        result.Scalars.Add(v.Length);
                    }
                }
            }

            return result;
        }

        private static int ClampIndex(int value, int count)
            => value < 0 ? 0 : (value > count - 1 ? count - 1 : value);

        private static Vector3d Lerp(Vector3d a, Vector3d b, double t) => a + (b - a) * t;

        public override string ToString()
            => $"TransientFrame(step {Step}, t={Time:0.###}s, {Nx}x{Ny}x{Nz}, u_max {MaxSpeed:0.##} m/s)";
    }
}
