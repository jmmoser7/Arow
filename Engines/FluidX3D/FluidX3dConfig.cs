using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Reader/writer for the flat <c>key = value</c> files exchanged with the FluidX3D
    /// bridge. The format is deliberately the one FluidX3D's own
    /// <c>Configuration_File</c> understands, so the C++ side needs no parser of its own.
    /// </summary>
    /// <remarks>
    /// FluidX3D's parser strips blank and comment lines with an index-shifting loop that
    /// skips the line after each removal, so two adjacent comments would leave one behind
    /// and abort the run. <see cref="Write"/> therefore emits data lines only; anything
    /// explanatory belongs in the case README.
    /// </remarks>
    internal sealed class FluidX3dConfig
    {
        private readonly List<KeyValuePair<string, string>> _entries
            = new List<KeyValuePair<string, string>>();

        private readonly Dictionary<string, string> _lookup
            = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public FluidX3dConfig Set(string key, string value)
        {
            var text = value ?? string.Empty;
            _entries.Add(new KeyValuePair<string, string>(key, text));
            _lookup[key] = text;
            return this;
        }

        public FluidX3dConfig Set(string key, double value)
            => Set(key, value.ToString("R", CultureInfo.InvariantCulture));

        public FluidX3dConfig Set(string key, int value)
            => Set(key, value.ToString(CultureInfo.InvariantCulture));

        public FluidX3dConfig Set(string key, long value)
            => Set(key, value.ToString(CultureInfo.InvariantCulture));

        public FluidX3dConfig Set(string key, bool value) => Set(key, value ? 1 : 0);

        public bool Has(string key) => _lookup.ContainsKey(key);

        public string GetString(string key, string fallback = null)
            => _lookup.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        public double GetDouble(string key, double fallback)
            => _lookup.TryGetValue(key, out var v) &&
               double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : fallback;

        public int GetInt(string key, int fallback)
            => _lookup.TryGetValue(key, out var v) &&
               int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : fallback;

        public void Write(string path)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var sb = new StringBuilder();
            for (var i = 0; i < _entries.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                sb.Append(_entries[i].Key).Append(" = ").Append(_entries[i].Value);
            }

            // No trailing newline: FluidX3D's parser would see a final empty entry.
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static bool TryRead(string path, out FluidX3dConfig config)
        {
            config = null;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            try
            {
                var parsed = new FluidX3dConfig();
                foreach (var raw in File.ReadAllLines(path))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                        continue;

                    var split = line.IndexOf('=');
                    if (split <= 0)
                        continue;

                    parsed.Set(line.Substring(0, split).Trim(), line.Substring(split + 1).Trim());
                }

                config = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
