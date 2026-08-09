using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Turns Grasshopper geometry into the binary STL that FluidX3D voxelises.
    /// FluidX3D only reads binary STL (its loader rejects ASCII outright), and it wants
    /// raw triangles in model units — the lattice mapping is applied on the C++ side from
    /// the cell size in the case config.
    /// </summary>
    internal static class FluidX3dGeometry
    {
        public const string StlFileName = "geometry.stl";

        public sealed class ExportResult
        {
            public long TriangleCount { get; set; }
            public BoundingBox Bounds { get; set; }
        }

        public static ExportResult ExportBinaryStl(IEnumerable<GeometryBase> geometry, string stlPath)
        {
            var combined = new Mesh();
            foreach (var geo in geometry ?? Array.Empty<GeometryBase>())
            {
                foreach (var m in Triangulate(geo))
                {
                    if (m == null || !m.IsValid) continue;
                    combined.Append(m);
                }
            }

            if (combined.Faces.Count == 0)
                throw new InvalidOperationException(
                    "No triangles to voxelise. Connect building or terrain geometry to Auto Mesh.");

            combined.Faces.ConvertQuadsToTriangles();
            combined.FaceNormals.ComputeFaceNormals();
            combined.Compact();

            WriteBinaryStl(stlPath, combined);

            return new ExportResult
            {
                TriangleCount = combined.Faces.Count,
                Bounds = combined.GetBoundingBox(true),
            };
        }

        private static IEnumerable<Mesh> Triangulate(GeometryBase geo)
        {
            switch (geo)
            {
                case null:
                    yield break;

                case Mesh mesh:
                    yield return mesh.DuplicateMesh();
                    yield break;

                case Brep brep:
                {
                    var mp = MeshingParameters.Default;
                    mp.SimplePlanes = true;
                    var meshes = Mesh.CreateFromBrep(brep, mp);
                    if (meshes != null)
                    {
                        foreach (var m in meshes)
                            yield return m;
                    }
                    yield break;
                }

                case Extrusion extrusion:
                {
                    var brep = extrusion.ToBrep();
                    if (brep != null)
                    {
                        foreach (var m in Triangulate(brep))
                            yield return m;
                    }
                    yield break;
                }

                case Surface surface:
                {
                    foreach (var m in Triangulate(surface.ToBrep()))
                        yield return m;
                    yield break;
                }
            }
        }

        private static void WriteBinaryStl(string path, Mesh mesh)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.ASCII))
            {
                var header = new byte[80];
                var banner = Encoding.ASCII.GetBytes("AeroGH FluidX3D geometry");
                Array.Copy(banner, header, Math.Min(banner.Length, header.Length));
                writer.Write(header);
                writer.Write((uint)mesh.Faces.Count);

                for (var i = 0; i < mesh.Faces.Count; i++)
                {
                    var face = mesh.Faces[i];
                    var a = mesh.Vertices[face.A];
                    var b = mesh.Vertices[face.B];
                    var c = mesh.Vertices[face.C];
                    var n = i < mesh.FaceNormals.Count
                        ? mesh.FaceNormals[i]
                        : Vector3f.Zero;

                    writer.Write(n.X); writer.Write(n.Y); writer.Write(n.Z);
                    writer.Write(a.X); writer.Write(a.Y); writer.Write(a.Z);
                    writer.Write(b.X); writer.Write(b.Y); writer.Write(b.Z);
                    writer.Write(c.X); writer.Write(c.Y); writer.Write(c.Z);
                    writer.Write((ushort)0);
                }
            }
        }

        /// <summary>Domain-shell mesh used as viewport feedback on the mesh handle.</summary>
        public static Mesh BuildDomainPreview(BoundingBox bounds)
        {
            if (!bounds.IsValid)
                return null;

            var box = new Box(bounds);
            var mesh = Mesh.CreateFromBox(box, 1, 1, 1);
            return mesh != null && mesh.IsValid ? mesh : null;
        }
    }
}
