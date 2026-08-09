using System;
using System.Collections.Generic;
using System.IO;

namespace AeroGH.Engines.Common
{
    /// <summary>
    /// Remembers where an engine lives between sessions.
    ///
    /// OpenFOAM can be found by looking in the places a package manager puts it. An engine
    /// distributed as a source tree cannot: it is wherever the user cloned it, and asking
    /// them to re-enter that on every definition would be its own kind of failure. So the
    /// path is configured once through the Install Engines component and kept here, in a
    /// plain key/value file next to the rest of the user's application data.
    /// </summary>
    internal static class EngineSettingsStore
    {
        public const string FluidX3dRoot = "fluidx3d.root";

        /// <summary>An explicit C++ compiler, for when the one to use is not the one on PATH.</summary>
        public const string FluidX3dCompiler = "fluidx3d.compiler";

        private static readonly object Gate = new object();
        private static Dictionary<string, string> _cache;

        private static string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AeroGH",
            "engines.ini");

        public static string Get(string key, string fallback = null)
        {
            lock (Gate)
            {
                Load();
                return _cache.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
                    ? value
                    : fallback;
            }
        }

        public static void Set(string key, string value)
        {
            lock (Gate)
            {
                Load();

                if (string.IsNullOrWhiteSpace(value))
                    _cache.Remove(key);
                else
                    _cache[key] = value.Trim();

                Save();
            }
        }

        private static void Load()
        {
            if (_cache != null) return;

            _cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (!File.Exists(SettingsPath)) return;

                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '#') continue;

                    var split = trimmed.IndexOf('=');
                    if (split <= 0) continue;

                    _cache[trimmed.Substring(0, split).Trim()] = trimmed.Substring(split + 1).Trim();
                }
            }
            catch
            {
                // An unreadable settings file must not stop the plugin loading; the user
                // just gets asked for the path again.
            }
        }

        private static void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var lines = new List<string> { "# AeroGH engine locations" };
                foreach (var kv in _cache)
                    lines.Add($"{kv.Key}={kv.Value}");

                File.WriteAllLines(SettingsPath, lines);
            }
            catch
            {
                // Best effort: the setting still applies for this session.
            }
        }
    }
}
