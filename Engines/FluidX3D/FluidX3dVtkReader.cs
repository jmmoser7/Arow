using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>One exported snapshot, identified by the time step in its filename.</summary>
    internal sealed class FluidX3dSnapshot
    {
        public string Path { get; set; }
        public long Step { get; set; }
        public string FieldPrefix { get; set; }

        public override string ToString() => $"{FieldPrefix}@{Step}";
    }

    /// <summary>
    /// Reads one FluidX3D VTK export.
    ///
    /// The files are legacy structured points with big-endian binary payloads, and they are
    /// large: a snapshot of a hundred-million-cell lattice is over a gigabyte. So the file
    /// is never loaded whole. The header is parsed once, and every sample seeks straight to
    /// the cells it needs - which is affordable because a uniform grid makes the offset of
    /// any cell a multiplication rather than a search.
    ///
    /// The values are already SI: FluidX3D converts on export once the unit system has been
    /// set, which the generated setup always does.
    /// </summary>
    internal sealed class FluidX3dVtkFrame : IDisposable
    {
        private FileStream _stream;
        private long _dataOffset;
        private readonly byte[] _scratch = new byte[64];

        public int Nx { get; private set; }
        public int Ny { get; private set; }
        public int Nz { get; private set; }

        /// <summary>Components per cell: 1 for a scalar field, 3 for a vector one.</summary>
        public int Components { get; private set; }

        public long Step { get; private set; }

        public bool IsVector => Components >= 3;

        public static FluidX3dVtkFrame Open(FluidX3dSnapshot snapshot)
        {
            var frame = new FluidX3dVtkFrame { Step = snapshot.Step };

            frame._stream = new FileStream(
                snapshot.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);

            try
            {
                frame.ParseHeader(snapshot.Path);
            }
            catch
            {
                frame.Dispose();
                throw;
            }

            return frame;
        }

        /// <summary>
        /// The header is ASCII and ends at the line before the payload. It is read a byte at
        /// a time rather than through a reader, because a buffered reader would swallow the
        /// start of the binary data along with the last line.
        /// </summary>
        private void ParseHeader(string path)
        {
            var dimensions = (int[])null;
            var line = new StringBuilder();

            while (true)
            {
                var b = _stream.ReadByte();
                if (b < 0)
                    throw new InvalidDataException($"{Path.GetFileName(path)} ended before its data section.");

                if (b != '\n')
                {
                    if (b != '\r') line.Append((char)b);
                    continue;
                }

                var text = line.ToString().Trim();
                line.Clear();

                if (text.StartsWith("DIMENSIONS", StringComparison.OrdinalIgnoreCase))
                {
                    dimensions = ParseInts(text, 3);
                }
                else if (text.StartsWith("SCALARS", StringComparison.OrdinalIgnoreCase))
                {
                    // "SCALARS data float 3" - the trailing count is the component count,
                    // which is how a vector field arrives in this dialect.
                    var parts = text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    Components = parts.Length >= 4 && int.TryParse(parts[3], out var c) ? c : 1;
                }
                else if (text.StartsWith("VECTORS", StringComparison.OrdinalIgnoreCase))
                {
                    Components = 3;
                }
                else if (text.StartsWith("LOOKUP_TABLE", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                else if (text.StartsWith("POINT_DATA", StringComparison.OrdinalIgnoreCase) && Components == 0)
                {
                    Components = 1;
                }
            }

            if (dimensions == null)
                throw new InvalidDataException($"{Path.GetFileName(path)} has no DIMENSIONS line.");

            Nx = Math.Max(dimensions[0], 1);
            Ny = Math.Max(dimensions[1], 1);
            Nz = Math.Max(dimensions[2], 1);
            if (Components <= 0) Components = 1;

            _dataOffset = _stream.Position;
        }

        private static int[] ParseInts(string line, int count)
        {
            var matches = Regex.Matches(line, @"-?\d+");
            if (matches.Count < count) return null;

            var result = new int[count];
            for (var i = 0; i < count; i++)
                result[i] = int.Parse(matches[i].Value, CultureInfo.InvariantCulture);
            return result;
        }

        /// <summary>
        /// Trilinear interpolation at a fractional cell coordinate, where (0,0,0) is the
        /// corner of the lattice and cell centres sit at the half-integers. Points outside
        /// the lattice clamp to the boundary cell rather than failing, so a sample plane
        /// that grazes the domain edge still returns the wall value.
        /// </summary>
        public bool TrySample(double cx, double cy, double cz, double[] into)
        {
            if (into == null || into.Length < Components) return false;

            // Cell centres are at index+0.5, so the interpolation lattice is offset by half
            // a cell from the coordinate the caller thinks in.
            SplitAxis(cx - 0.5, Nx, out var i0, out var i1, out var tx);
            SplitAxis(cy - 0.5, Ny, out var j0, out var j1, out var ty);
            SplitAxis(cz - 0.5, Nz, out var k0, out var k1, out var tz);

            var corner = new double[Components];
            for (var c = 0; c < Components; c++) into[c] = 0.0;

            for (var dz = 0; dz < 2; dz++)
            {
                var k = dz == 0 ? k0 : k1;
                var wz = dz == 0 ? 1.0 - tz : tz;
                if (wz <= 0) continue;

                for (var dy = 0; dy < 2; dy++)
                {
                    var j = dy == 0 ? j0 : j1;
                    var wy = dy == 0 ? 1.0 - ty : ty;
                    if (wy <= 0) continue;

                    for (var dx = 0; dx < 2; dx++)
                    {
                        var i = dx == 0 ? i0 : i1;
                        var wx = dx == 0 ? 1.0 - tx : tx;
                        if (wx <= 0) continue;

                        if (!TryReadCell(i, j, k, corner)) return false;

                        var w = wx * wy * wz;
                        for (var c = 0; c < Components; c++)
                            into[c] += corner[c] * w;
                    }
                }
            }

            return true;
        }

        private static void SplitAxis(double coordinate, int count, out int low, out int high, out double t)
        {
            var floor = Math.Floor(coordinate);
            t = coordinate - floor;

            low = (int)floor;
            high = low + 1;

            if (low < 0) { low = 0; high = 0; t = 0; }
            else if (high > count - 1) { low = count - 1; high = count - 1; t = 0; }
        }

        /// <summary>One cell's components, in SI. False when the index is off the lattice.</summary>
        public bool TryReadCell(int x, int y, int z, double[] into)
        {
            if (x < 0 || y < 0 || z < 0 || x >= Nx || y >= Ny || z >= Nz) return false;

            var index = (long)x + ((long)y + (long)z * Ny) * Nx;
            var bytes = Components * 4;
            var offset = _dataOffset + index * bytes;

            _stream.Seek(offset, SeekOrigin.Begin);

            var read = 0;
            while (read < bytes)
            {
                var got = _stream.Read(_scratch, read, bytes - read);
                if (got <= 0) return false;
                read += got;
            }

            for (var c = 0; c < Components; c++)
                into[c] = BigEndianFloat(_scratch, c * 4);

            return true;
        }

        /// <summary>
        /// Legacy VTK is big-endian regardless of the machine that wrote it, so the bytes
        /// have to be reversed on every platform AeroGH runs on.
        /// </summary>
        private static float BigEndianFloat(byte[] buffer, int offset)
        {
            var value = ((uint)buffer[offset] << 24) |
                        ((uint)buffer[offset + 1] << 16) |
                        ((uint)buffer[offset + 2] << 8) |
                        buffer[offset + 3];

            var bytes = BitConverter.GetBytes(value);
            return BitConverter.ToSingle(bytes, 0);
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }

    /// <summary>Finds the snapshots a finished run left behind.</summary>
    internal static class FluidX3dVtkReader
    {
        /// <summary>
        /// FluidX3D names exports "&lt;field&gt;-&lt;timestep&gt;.vtk" and places them under an
        /// export folder beside the binary. The search is recursive because the exact layout
        /// under that folder is the engine's business, not ours.
        /// </summary>
        public static List<FluidX3dSnapshot> Discover(string caseDirectory, string fieldPrefix)
        {
            var found = new List<FluidX3dSnapshot>();
            if (string.IsNullOrWhiteSpace(caseDirectory) || !Directory.Exists(caseDirectory))
                return found;

            var pattern = new Regex(
                @"^" + Regex.Escape(fieldPrefix) + @"-(\d+)\.vtk$",
                RegexOptions.IgnoreCase);

            foreach (var path in Directory.GetFiles(caseDirectory, "*.vtk", SearchOption.AllDirectories))
            {
                var match = pattern.Match(Path.GetFileName(path));
                if (!match.Success) continue;

                if (!long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var step))
                    continue;

                found.Add(new FluidX3dSnapshot { Path = path, Step = step, FieldPrefix = fieldPrefix });
            }

            found.Sort((a, b) => a.Step.CompareTo(b.Step));
            return found;
        }

        /// <summary>Remove previous exports so a re-run's frames cannot be mixed with the last one's.</summary>
        public static void ClearExports(string caseDirectory)
        {
            if (string.IsNullOrWhiteSpace(caseDirectory) || !Directory.Exists(caseDirectory))
                return;

            foreach (var path in Directory.GetFiles(caseDirectory, "*.vtk", SearchOption.AllDirectories))
            {
                try { File.Delete(path); }
                catch (IOException) { /* a locked viewer window is not a reason to fail the run */ }
            }
        }
    }
}
