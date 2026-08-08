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

    /// <summary>
    /// Well-known schema and key names for the settings bag. Engine-only knobs travel here
    /// rather than in the neutral contract, so naming them in one place keeps the writer and
    /// whoever populates the bag from drifting apart.
    /// </summary>
    public static class SettingsSchema
    {
        /// <summary>snappyHexMesh knobs that have no meaning on a uniform lattice.</summary>
        public const string OpenFoamSnappy = "openfoam.snappy";

        /// <summary>int: snappyHexMesh surface refinement level.</summary>
        public const string SurfaceRefinementLevel = "surfaceRefinementLevel";

        /// <summary>int: prism layers grown on walls.</summary>
        public const string LayerCount = "layerCount";

        /// <summary>double[]: near-wall expansion ratios.</summary>
        public const string GradingRatios = "gradingRatios";

        /// <summary>Lattice-Boltzmann knobs that have no meaning on a body-fitted mesh.</summary>
        public const string FluidX3d = "fluidx3d";

        /// <summary>
        /// double: device memory the lattice may occupy, in GB. A uniform grid has to
        /// resolve the whole domain at its finest size, so this is the dial that decides
        /// how fine it is allowed to get.
        /// </summary>
        public const string MemoryBudgetGb = "memoryBudgetGb";

        /// <summary>
        /// double: reference speed in lattice units. Lower is more stable and more accurate
        /// but needs proportionally more time steps for the same physical duration.
        /// </summary>
        public const string TargetLatticeVelocity = "targetLatticeVelocity";

        /// <summary>int: OpenCL device to run on, when the machine has more than one.</summary>
        public const string DeviceIndex = "deviceIndex";
    }
}
