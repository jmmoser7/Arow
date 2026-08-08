using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;

namespace AeroGH.Core
{
    /// <summary>
    /// Loads 24×24 Grasshopper component icons embedded from
    /// <c>Components/IconsIndividual_25/*.png</c>. Keys are component NickNames
    /// (e.g. "WindBox", "ABL") matching the PNG filenames.
    /// </summary>
    public static class AeroIcons
    {
        private static readonly Assembly Asm = typeof(AeroIcons).Assembly;
        private static readonly Dictionary<string, Bitmap> Cache =
            new Dictionary<string, Bitmap>(StringComparer.Ordinal);

        /// <summary>Return a cached icon bitmap, or null if the resource is missing.</summary>
        public static Bitmap Get(string nickName)
        {
            if (string.IsNullOrWhiteSpace(nickName))
                return null;

            lock (Cache)
            {
                if (Cache.TryGetValue(nickName, out var cached))
                    return cached;

                var resource = "AeroGH.Icons." + nickName + ".png";
                using (var stream = Asm.GetManifestResourceStream(resource))
                {
                    if (stream == null)
                        return null;

                    var bmp = new Bitmap(stream);
                    Cache[nickName] = bmp;
                    return bmp;
                }
            }
        }
    }
}
