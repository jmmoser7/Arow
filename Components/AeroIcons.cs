using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;

namespace AeroGH.Core
{
    /// <summary>
    /// Loads 24×24 Grasshopper component icons embedded from
    /// <c>Components/IconsIndividual_25/*.png</c>. Keys are component NickNames
    /// (e.g. "WindBox", "ABL") matching the PNG filenames.
    ///
    /// The source artwork is a single-hue glyph set. Icons are recoloured per ribbon
    /// panel at load time so a capsule's pipeline stage is readable at canvas zoom,
    /// where the glyph itself is only a few pixels across.
    /// </summary>
    public static class AeroIcons
    {
        private static readonly Assembly Asm = typeof(AeroIcons).Assembly;
        private static readonly Dictionary<string, Bitmap> Cache =
            new Dictionary<string, Bitmap>(StringComparer.Ordinal);

        /// <summary>
        /// Per-panel accent colours. Warm upstream (geometry/boundaries), green through
        /// meshing, blue for the solve, violet/amber for post-processing: the eye can sort
        /// a canvas by stage without reading a single caption.
        /// </summary>
        private static readonly Dictionary<string, Color> PanelColors =
            new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase)
            {
                { AeroCategories.Lists,         Color.FromArgb(0x6B, 0x72, 0x80) }, // slate
                { AeroCategories.Geometry,      Color.FromArgb(0xE0, 0x6C, 0x2C) }, // orange
                { AeroCategories.Boundary,      Color.FromArgb(0xD1, 0x3F, 0x5B) }, // red
                { AeroCategories.Meshing,       Color.FromArgb(0x2F, 0x9E, 0x5F) }, // green
                { AeroCategories.Solver,        Color.FromArgb(0x1F, 0x6F, 0xC4) }, // blue
                { AeroCategories.Buoyancy,      Color.FromArgb(0xC2, 0x8C, 0x12) }, // amber
                { AeroCategories.Results,       Color.FromArgb(0x6D, 0x45, 0xC9) }, // violet
                { AeroCategories.Visualization, Color.FromArgb(0x9C, 0x3B, 0xA8) }, // magenta
                { AeroCategories.Climate,       Color.FromArgb(0x10, 0x8B, 0x92) }, // teal
                { AeroCategories.Utilities,     Color.FromArgb(0x53, 0x5B, 0x69) }, // grey
            };

        /// <summary>Return a cached icon bitmap, or null if the resource is missing.</summary>
        public static Bitmap Get(string nickName) => Get(nickName, null);

        /// <summary>
        /// Return a cached icon tinted for its ribbon panel. An unknown panel returns the
        /// artwork untouched rather than guessing a colour.
        /// </summary>
        public static Bitmap Get(string nickName, string panel)
        {
            if (string.IsNullOrWhiteSpace(nickName))
                return null;

            var key = nickName + "|" + (panel ?? string.Empty);

            lock (Cache)
            {
                if (Cache.TryGetValue(key, out var cached))
                    return cached;

                var source = Load(nickName);
                if (source == null)
                    return null;

                var bmp = panel != null && PanelColors.TryGetValue(panel, out var color)
                    ? Tint(source, color)
                    : source;

                Cache[key] = bmp;
                return bmp;
            }
        }

        private static Bitmap Load(string nickName)
        {
            var resource = "AeroGH.Icons." + nickName + ".png";
            using (var stream = Asm.GetManifestResourceStream(resource))
            {
                if (stream == null)
                    return null;
                return new Bitmap(stream);
            }
        }

        /// <summary>
        /// Recolour a single-hue glyph to <paramref name="color"/>, keeping its alpha and
        /// relative luminance so antialiased edges stay smooth. Grasshopper draws icons on
        /// both light and dark capsules, so the glyph keeps its own shading rather than
        /// being flattened to a solid silhouette.
        /// </summary>
        private static Bitmap Tint(Bitmap source, Color color)
        {
            var result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);

            using (var g = Graphics.FromImage(result))
            {
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(source, 0, 0, source.Width, source.Height);
            }

            for (var y = 0; y < result.Height; y++)
            {
                for (var x = 0; x < result.Width; x++)
                {
                    var px = result.GetPixel(x, y);
                    if (px.A == 0) continue;

                    // Darker source pixels stay darker in the target hue.
                    var luma = (0.299 * px.R + 0.587 * px.G + 0.114 * px.B) / 255.0;
                    var shade = 0.45 + 0.55 * luma;

                    result.SetPixel(x, y, Color.FromArgb(
                        px.A,
                        Clamp(color.R * shade),
                        Clamp(color.G * shade),
                        Clamp(color.B * shade)));
                }
            }

            source.Dispose();
            return result;
        }

        private static int Clamp(double v) => v < 0 ? 0 : v > 255 ? 255 : (int)Math.Round(v);
    }
}
