using System;
using System.Collections.Generic;
using System.IO;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// The uniform lattice a FluidX3D case runs on. Lattice-Boltzmann does not body-fit a
    /// mesh; it voxelises geometry into a regular Cartesian grid, so "meshing" here is
    /// choosing an isotropic cell size and the resulting grid extents.
    /// </summary>
    internal sealed class FluidX3dLatticePlan
    {
        /// <summary>Lattice extent in model units. Grown from the requested domain so it is an exact multiple of <see cref="CellSize"/>.</summary>
        public BoundingBox Domain { get; set; }

        public int Nx { get; set; }
        public int Ny { get; set; }
        public int Nz { get; set; }

        /// <summary>Isotropic cell size in model units (metres).</summary>
        public double CellSize { get; set; }

        /// <summary>Bounds of the voxelised geometry, used to place the STL exactly on the lattice.</summary>
        public BoundingBox GeometryBounds { get; set; }

        public long TriangleCount { get; set; }

        public long CellCount => (long)Nx * Ny * Nz;

        /// <summary>D3Q19 with FP16S storage, which is what the AeroGH bridge is configured for.</summary>
        public const int BytesPerCell = 55;

        public double EstimatedVramMb => CellCount * BytesPerCell / (1024.0 * 1024.0);

        public Point3d Origin => Domain.Min;

        // ---- Presets ---------------------------------------------------------

        /// <summary>
        /// Cell budget per quality preset. These are smaller than FluidX3D alone could
        /// handle because a live run pays twice for grid size: VRAM at 55 bytes a cell,
        /// and a full velocity readback per exported frame (the engine has no partial
        /// copy). 8M cells is roughly 440 MB resident and 96 MB a frame, which still
        /// animates on a mid-range card.
        /// </summary>
        private static long BudgetFor(string qualityPreset)
        {
            switch ((qualityPreset ?? "balanced").Trim().ToLowerInvariant())
            {
                case "draft": return 2_000_000L;
                case "fine": return 32_000_000L;
                default: return 8_000_000L;
            }
        }

        /// <summary>Hard ceiling so a mistyped cell size cannot ask for a terabyte of VRAM.</summary>
        private const long MaxCells = 512_000_000L;

        private const int MinCellsPerAxis = 16;

        public static FluidX3dLatticePlan Create(MeshSpec spec, IList<string> report)
        {
            if (spec == null)
                throw new ArgumentNullException(nameof(spec));

            var bounds = ResolveDomainBounds(spec);
            if (!bounds.IsValid)
                throw new InvalidOperationException(
                    "The FluidX3D lattice needs a valid domain. Connect a Wind Domain component to Auto Mesh.");

            var size = bounds.Diagonal;
            var volume = Math.Max(size.X, 1e-6) * Math.Max(size.Y, 1e-6) * Math.Max(size.Z, 1e-6);

            var cellSize = spec.BaseCellSize;
            if (cellSize <= 0)
            {
                var budget = BudgetFor(spec.QualityPreset);
                cellSize = Math.Pow(volume / budget, 1.0 / 3.0);
                report?.Add($"Cell size derived from '{spec.QualityPreset ?? "balanced"}' preset: {cellSize:0.###} m");
            }

            var nx = AxisCount(size.X, cellSize);
            var ny = AxisCount(size.Y, cellSize);
            var nz = AxisCount(size.Z, cellSize);

            // Shrinking the grid means coarsening it: scale the cell size until the cell
            // count fits, rather than clipping the domain the user asked for.
            var cells = (long)nx * ny * nz;
            if (cells > MaxCells)
            {
                var factor = Math.Pow(cells / (double)MaxCells, 1.0 / 3.0);
                cellSize *= factor;
                nx = AxisCount(size.X, cellSize);
                ny = AxisCount(size.Y, cellSize);
                nz = AxisCount(size.Z, cellSize);
                report?.Add($"Cell size coarsened to {cellSize:0.###} m to stay under {MaxCells:N0} cells.");
            }

            // The lattice covers whole cells, so extend the domain maximum instead of
            // letting the last row of cells fall outside the box the user defined.
            var min = bounds.Min;
            var max = new Point3d(
                min.X + nx * cellSize,
                min.Y + ny * cellSize,
                min.Z + nz * cellSize);

            return new FluidX3dLatticePlan
            {
                Domain = new BoundingBox(min, max),
                Nx = nx,
                Ny = ny,
                Nz = nz,
                CellSize = cellSize,
            };
        }

        private static int AxisCount(double length, double cellSize)
        {
            var n = (int)Math.Ceiling(Math.Max(length, 0.0) / Math.Max(cellSize, 1e-9));
            if (n < MinCellsPerAxis) n = MinCellsPerAxis;
            if (n % 2 != 0) n++;
            return n;
        }

        private static BoundingBox ResolveDomainBounds(MeshSpec spec)
        {
            var domain = spec.Domain;
            if (domain != null)
            {
                if (domain.Bounds.IsValid)
                    return domain.Bounds;
                if (domain.Boundary != null && domain.Boundary.IsValid)
                    return domain.Boundary.GetBoundingBox(true);
            }

            var union = BoundingBox.Empty;
            foreach (var geo in spec.Geometry)
            {
                if (geo == null) continue;
                union.Union(geo.GetBoundingBox(true));
            }

            return union;
        }

        // ---- Persistence -----------------------------------------------------

        public const string FileName = "lattice.cfg";

        public void Save(string caseDirectory)
        {
            var cfg = new FluidX3dConfig()
                .Set("lattice_version", 1)
                .Set("resolution_x", Nx)
                .Set("resolution_y", Ny)
                .Set("resolution_z", Nz)
                .Set("cell_size", CellSize)
                .Set("domain_min_x", Domain.Min.X)
                .Set("domain_min_y", Domain.Min.Y)
                .Set("domain_min_z", Domain.Min.Z)
                .Set("domain_max_x", Domain.Max.X)
                .Set("domain_max_y", Domain.Max.Y)
                .Set("domain_max_z", Domain.Max.Z)
                .Set("triangle_count", TriangleCount);

            if (GeometryBounds.IsValid)
            {
                cfg.Set("geometry_min_x", GeometryBounds.Min.X)
                   .Set("geometry_min_y", GeometryBounds.Min.Y)
                   .Set("geometry_min_z", GeometryBounds.Min.Z)
                   .Set("geometry_max_x", GeometryBounds.Max.X)
                   .Set("geometry_max_y", GeometryBounds.Max.Y)
                   .Set("geometry_max_z", GeometryBounds.Max.Z);
            }

            cfg.Write(Path.Combine(caseDirectory, FileName));
        }

        public static bool TryLoad(string caseDirectory, out FluidX3dLatticePlan plan)
        {
            plan = null;
            if (string.IsNullOrWhiteSpace(caseDirectory))
                return false;

            if (!FluidX3dConfig.TryRead(Path.Combine(caseDirectory, FileName), out var cfg))
                return false;

            var nx = cfg.GetInt("resolution_x", 0);
            var ny = cfg.GetInt("resolution_y", 0);
            var nz = cfg.GetInt("resolution_z", 0);
            var cellSize = cfg.GetDouble("cell_size", 0);
            if (nx <= 0 || ny <= 0 || nz <= 0 || cellSize <= 0)
                return false;

            var min = new Point3d(
                cfg.GetDouble("domain_min_x", 0),
                cfg.GetDouble("domain_min_y", 0),
                cfg.GetDouble("domain_min_z", 0));
            var max = new Point3d(
                cfg.GetDouble("domain_max_x", min.X + nx * cellSize),
                cfg.GetDouble("domain_max_y", min.Y + ny * cellSize),
                cfg.GetDouble("domain_max_z", min.Z + nz * cellSize));

            var loaded = new FluidX3dLatticePlan
            {
                Nx = nx,
                Ny = ny,
                Nz = nz,
                CellSize = cellSize,
                Domain = new BoundingBox(min, max),
                TriangleCount = cfg.GetInt("triangle_count", 0),
            };

            if (cfg.Has("geometry_min_x"))
            {
                loaded.GeometryBounds = new BoundingBox(
                    new Point3d(
                        cfg.GetDouble("geometry_min_x", 0),
                        cfg.GetDouble("geometry_min_y", 0),
                        cfg.GetDouble("geometry_min_z", 0)),
                    new Point3d(
                        cfg.GetDouble("geometry_max_x", 0),
                        cfg.GetDouble("geometry_max_y", 0),
                        cfg.GetDouble("geometry_max_z", 0)));
            }

            plan = loaded;
            return true;
        }

        /// <summary>Export stride that keeps a live frame under <paramref name="maxSamples"/> points.</summary>
        public int DownsampleFor(int maxSamples)
        {
            if (maxSamples <= 0)
                return 1;

            var stride = 1;
            while (SamplesFor(stride) > maxSamples && stride < 64)
                stride++;
            return stride;
        }

        public long SamplesFor(int stride)
        {
            stride = Math.Max(1, stride);
            long ex = (Nx + stride - 1) / stride;
            long ey = (Ny + stride - 1) / stride;
            long ez = (Nz + stride - 1) / stride;
            return ex * ey * ez;
        }

        public override string ToString()
            => $"FluidX3dLatticePlan({Nx}x{Ny}x{Nz} @ {CellSize:0.###} m, {CellCount:N0} cells)";
    }
}
