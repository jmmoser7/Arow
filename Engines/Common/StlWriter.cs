using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AeroGH.Core;
using Rhino.Geometry;

namespace AeroGH.Engines.Common
{
    /// <summary>
    /// Turns Grasshopper geometry into an STL triangle soup.
    ///
    /// Both engine families start from the same thing: OpenFOAM hands the STL to
    /// snappyHexMesh to cut the mesh around, and a lattice code voxelizes it into the grid.
    /// Neither cares how the surfaces were modelled, so the conversion belongs in one place
    /// rather than inside whichever engine happened to need it first.
    /// </summary>
    internal static class StlWriter
    {
        /// <summary>
        /// Merge geometry into a single triangulated mesh with consistent outward normals.
        /// Consistency matters downstream: an inside-out facet makes a voxelizer disagree
        /// with itself about which side of the surface is solid.
        /// </summary>
        public static Mesh Triangulate(IEnumerable<GeometryBase> geometry)
        {
            var parts = new List<Mesh>();
            foreach (var geo in geometry ?? Enumerable.Empty<GeometryBase>())
            {
                if (geo == null) continue;
                foreach (var m in MeshFromGeometry(geo))
                {
                    if (m == null || !m.IsValid) continue;
                    parts.Add(m);
                }
            }

            // Nothing to merge: return before allocating a mesh, so "no geometry" costs
            // nothing and stays answerable without a running Rhino.
            if (parts.Count == 0)
                return null;

            var combined = new Mesh();
            foreach (var part in parts)
                combined.Append(part);

            if (!combined.IsValid || combined.Faces.Count == 0)
                return null;

            combined.Faces.ConvertQuadsToTriangles();
            combined.Normals.ComputeNormals();
            combined.FaceNormals.ComputeFaceNormals();
            combined.UnifyNormals();
            return combined;
        }

        /// <summary>Triangulate and write, failing with a message that names the cause.</summary>
        public static Mesh Write(IEnumerable<GeometryBase> geometry, string path, bool binary)
        {
            var mesh = Triangulate(geometry);
            if (mesh == null)
            {
                throw new InvalidOperationException(
                    "The supplied geometry did not yield a valid triangulated surface for STL export. " +
                    "Breps must be meshable and meshes must have faces.");
            }

            if (binary)
                WriteBinary(path, mesh);
            else
                WriteAscii(path, mesh);

            return mesh;
        }

        private static IEnumerable<Mesh> MeshFromGeometry(GeometryBase geo)
        {
            if (geo is Mesh mesh)
            {
                yield return mesh.DuplicateMesh();
                yield break;
            }

            if (geo is Brep brep)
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

            if (geo is Extrusion ext && ext.ToBrep() is Brep extBrep)
            {
                foreach (var m in MeshFromGeometry(extBrep))
                    yield return m;
            }
        }

        public static void WriteAscii(string path, Mesh mesh)
        {
            EnsureDirectory(path);

            var sb = new StringBuilder();
            sb.AppendLine("solid geometry");
            foreach (var (a, b, c, n) in Facets(mesh))
            {
                sb.AppendLine($"  facet normal {Fmt(n.X)} {Fmt(n.Y)} {Fmt(n.Z)}");
                sb.AppendLine("    outer loop");
                sb.AppendLine($"      vertex {Fmt(a.X)} {Fmt(a.Y)} {Fmt(a.Z)}");
                sb.AppendLine($"      vertex {Fmt(b.X)} {Fmt(b.Y)} {Fmt(b.Z)}");
                sb.AppendLine($"      vertex {Fmt(c.X)} {Fmt(c.Y)} {Fmt(c.Z)}");
                sb.AppendLine("    endloop");
                sb.AppendLine("  endfacet");
            }
            sb.AppendLine("endsolid geometry");

            File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        }

        /// <summary>
        /// Binary STL: an order of magnitude smaller than ASCII for a city block, which
        /// matters when the file is being handed to a voxelizer at every run.
        /// </summary>
        public static void WriteBinary(string path, Mesh mesh)
        {
            EnsureDirectory(path);

            var facets = Facets(mesh).ToList();

            using (var stream = File.Create(path))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[80]);
                writer.Write((uint)facets.Count);

                foreach (var (a, b, c, n) in facets)
                {
                    writer.Write((float)n.X); writer.Write((float)n.Y); writer.Write((float)n.Z);
                    writer.Write((float)a.X); writer.Write((float)a.Y); writer.Write((float)a.Z);
                    writer.Write((float)b.X); writer.Write((float)b.Y); writer.Write((float)b.Z);
                    writer.Write((float)c.X); writer.Write((float)c.Y); writer.Write((float)c.Z);
                    writer.Write((ushort)0);
                }
            }
        }

        private static IEnumerable<(Point3d A, Point3d B, Point3d C, Vector3d Normal)> Facets(Mesh mesh)
        {
            mesh.Faces.ConvertQuadsToTriangles();

            for (var i = 0; i < mesh.Faces.Count; i++)
            {
                var face = mesh.Faces[i];
                var a = mesh.Vertices[face.A];
                var b = mesh.Vertices[face.B];
                var c = mesh.Vertices[face.C];

                var n = Vector3d.CrossProduct(b - a, c - a);
                GeometryMath.TryNormalize(ref n);

                yield return (a, b, c, n);
            }
        }

        private static void EnsureDirectory(string path)
            => Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");

        private static string Fmt(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    }
}
