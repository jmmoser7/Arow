using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Reader for the <c>AFX1</c> frame files the FluidX3D bridge drops while it runs.
    /// The format is a fixed 64-byte little-endian header followed by an interleaved
    /// velocity grid, so a frame is one buffered read plus a blit — cheap enough to keep
    /// up with a live view. The matching writer lives in the C++ bridge; keep both sides
    /// in step when changing the layout.
    /// </summary>
    internal static class FluidX3dFrameCodec
    {
        public const string Magic = "AFX1";
        public const int HeaderBytes = 64;
        public const string FrameExtension = ".afx";

        [Flags]
        private enum FrameFlags
        {
            None = 0,
            SolidMask = 1 << 0,
            Pressure = 1 << 1,
        }

        public static TransientFrame Read(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return Read(stream, path);
        }

        public static TransientFrame Read(Stream stream, string sourcePath = null)
        {
            using (var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true))
            {
                var magic = new string(reader.ReadChars(4));
                if (!string.Equals(magic, Magic, StringComparison.Ordinal))
                    throw new InvalidDataException($"Not a FluidX3D live frame (bad magic '{magic}').");

                var headerBytes = reader.ReadUInt32();
                if (headerBytes < HeaderBytes)
                    throw new InvalidDataException("FluidX3D live frame header is truncated.");

                var step = (int)reader.ReadUInt32();
                var time = reader.ReadSingle();
                var originX = reader.ReadSingle();
                var originY = reader.ReadSingle();
                var originZ = reader.ReadSingle();
                var spacing = reader.ReadSingle();
                var nx = (int)reader.ReadUInt32();
                var ny = (int)reader.ReadUInt32();
                var nz = (int)reader.ReadUInt32();
                var flags = (FrameFlags)reader.ReadUInt32();
                var uMax = reader.ReadSingle();
                var uMean = reader.ReadSingle();

                // Skip reserved words plus any header the bridge may have grown.
                var consumed = 56;
                stream.Seek(headerBytes - consumed, SeekOrigin.Current);

                if (nx <= 0 || ny <= 0 || nz <= 0)
                    throw new InvalidDataException("FluidX3D live frame has an empty grid.");

                var count = (long)nx * ny * nz;
                if (count > int.MaxValue / 3)
                    throw new InvalidDataException("FluidX3D live frame is too large to read.");

                var frame = new TransientFrame
                {
                    Step = step,
                    Time = time,
                    Nx = nx,
                    Ny = ny,
                    Nz = nz,
                    Origin = new Point3d(originX, originY, originZ),
                    Spacing = spacing,
                    MaxSpeed = uMax,
                    MeanSpeed = uMean,
                    Engine = SolverEngine.FluidX3D,
                    CaseDirectory = ResolveCaseDirectory(sourcePath),
                    Velocity = ReadFloats(reader, (int)count * 3),
                };

                if ((flags & FrameFlags.Pressure) != 0)
                    frame.Pressure = ReadFloats(reader, (int)count);

                if ((flags & FrameFlags.SolidMask) != 0)
                    frame.Solid = reader.ReadBytes((int)count);

                return frame;
            }
        }

        private static float[] ReadFloats(BinaryReader reader, int count)
        {
            var bytes = reader.ReadBytes(count * sizeof(float));
            if (bytes.Length != count * sizeof(float))
                throw new EndOfStreamException("FluidX3D live frame payload is truncated.");

            var values = new float[count];
            Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            return values;
        }

        private static string ResolveCaseDirectory(string framePath)
        {
            if (string.IsNullOrWhiteSpace(framePath))
                return null;

            // <case>/live/frame_000123.afx and <case>/export/final.afx both sit one
            // folder below the case root.
            var folder = Path.GetDirectoryName(Path.GetFullPath(framePath));
            return Path.GetDirectoryName(folder);
        }
    }

    /// <summary>
    /// Tails the directory the bridge writes frames into. Only the newest frame matters
    /// for a live view, so older files are consumed and deleted rather than queued — the
    /// viewport should show current flow, not replay a backlog.
    /// </summary>
    internal sealed class FluidX3dFrameStream
    {
        private readonly string _directory;
        private long _lastFrameId = -1;

        public FluidX3dFrameStream(string directory)
        {
            _directory = directory;
        }

        public int FramesRead { get; private set; }

        public TransientFrame Latest { get; private set; }

        /// <summary>
        /// Reads the newest unseen frame, discarding any that piled up behind it.
        /// Returns null when nothing new has landed or the file is still being written.
        /// </summary>
        public TransientFrame TryTakeNewest()
        {
            if (string.IsNullOrWhiteSpace(_directory) || !Directory.Exists(_directory))
                return null;

            string[] files;
            try
            {
                files = Directory.GetFiles(_directory, "*" + FluidX3dFrameCodec.FrameExtension);
            }
            catch (IOException)
            {
                return null;
            }

            if (files.Length == 0)
                return null;

            var candidates = files
                .Select(path => new { Path = path, Id = FrameId(path) })
                .Where(x => x.Id > _lastFrameId)
                .OrderBy(x => x.Id)
                .ToList();

            if (candidates.Count == 0)
                return null;

            var newest = candidates[candidates.Count - 1];

            TransientFrame frame;
            try
            {
                frame = FluidX3dFrameCodec.Read(newest.Path);
            }
            catch (IOException)
            {
                // Still being flushed; pick it up on the next poll.
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                // Windows reports a delete-pending file this way rather than as an IOException.
                return null;
            }
            catch (InvalidDataException)
            {
                _lastFrameId = newest.Id;
                TryDelete(newest.Path);
                return null;
            }

            _lastFrameId = newest.Id;
            FramesRead++;
            Latest = frame;

            foreach (var stale in candidates)
                TryDelete(stale.Path);

            return frame;
        }

        private static long FrameId(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path) ?? string.Empty;
            var digits = new StringBuilder();
            foreach (var c in name)
            {
                if (char.IsDigit(c))
                    digits.Append(c);
            }

            return digits.Length > 0 && long.TryParse(digits.ToString(), out var id) ? id : 0;
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { /* the writer still owns it; it will be overwritten */ }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Newest frame already on disk, used to recover results after a run ends.</summary>
        public static TransientFrame ReadNewestFrom(params string[] directories)
        {
            foreach (var directory in directories ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                    continue;

                var files = Directory.GetFiles(directory, "*" + FluidX3dFrameCodec.FrameExtension)
                    .OrderBy(File.GetLastWriteTimeUtc)
                    .ToList();

                for (var i = files.Count - 1; i >= 0; i--)
                {
                    try { return FluidX3dFrameCodec.Read(files[i]); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (InvalidDataException) { }
                }
            }

            return null;
        }

        /// <summary>All frames on disk, newest last, for time-addressed reads.</summary>
        public static IReadOnlyList<string> ListFrames(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return Array.Empty<string>();

            return Directory.GetFiles(directory, "*" + FluidX3dFrameCodec.FrameExtension)
                .OrderBy(File.GetLastWriteTimeUtc)
                .ToList();
        }
    }
}
