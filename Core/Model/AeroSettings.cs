using System.Collections.Generic;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// Generic, serializable key/value bag used by "Settings" companion components
    /// (the native "Mesh Brep + Custom Mesh Settings" pattern). Power users feed an
    /// <see cref="AeroSettings"/> into a single optional input to override advanced
    /// dictionary parameters without bloating the main component's input list.
    /// </summary>
    public sealed class AeroSettings
    {
        /// <summary>Identifies which settings schema this bag targets (e.g. "snappyHexMesh", "fvSolution").</summary>
        public string Schema { get; set; } = "generic";

        /// <summary>Advanced parameter overrides. Values are primitives, strings, or lists thereof.</summary>
        public Dictionary<string, object> Values { get; } = new Dictionary<string, object>();

        public AeroSettings() { }

        public AeroSettings(string schema)
        {
            Schema = schema;
        }

        public bool TryGet<T>(string key, out T value)
        {
            value = default;
            if (Values.TryGetValue(key, out var raw) && raw is T typed)
            {
                value = typed;
                return true;
            }
            return false;
        }

        public T GetOrDefault<T>(string key, T fallback)
            => TryGet<T>(key, out var v) ? v : fallback;

        public AeroSettings Set(string key, object value)
        {
            Values[key] = value;
            return this;
        }

        public AeroSettings Duplicate()
        {
            var copy = new AeroSettings(Schema);
            foreach (var kv in Values)
                copy.Values[kv.Key] = kv.Value;
            return copy;
        }

        public override string ToString() => $"AeroSettings({Schema}, {Values.Count} values)";
    }
}
