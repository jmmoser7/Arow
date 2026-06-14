using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// A named boundary/patch assignment. One class covers all boundary kinds; only
    /// the fields relevant to <see cref="Kind"/> are populated. Engine providers map
    /// these onto OpenFOAM patch dictionaries (or LBM equivalents).
    /// </summary>
    public sealed class BoundaryCondition
    {
        public BoundaryKind Kind { get; set; }

        /// <summary>Patch name written to the case (auto-generated if empty).</summary>
        public string Name { get; set; }

        /// <summary>Surfaces the patch applies to (Breps or Meshes). May be empty for global inflow/outlet.</summary>
        public List<GeometryBase> Surfaces { get; } = new List<GeometryBase>();

        // ---- Inflow (ABL / uniform) ----
        public double ReferenceSpeed { get; set; }
        public double ReferenceHeight { get; set; } = 10.0;
        public double RoughnessZ0 { get; set; } = 0.03;
        /// <summary>Meteorological wind direction in degrees (0 = from North). Used to derive the inlet vector.</summary>
        public double DirectionDegrees { get; set; }
        /// <summary>Explicit inflow direction; if null it is derived from <see cref="DirectionDegrees"/>.</summary>
        public Vector3d? Direction { get; set; }

        // ---- Thermal ----
        public ThermalBoundaryMode ThermalMode { get; set; } = ThermalBoundaryMode.FixedTemperature;
        /// <summary>Temperature in Kelvin (FixedTemperature mode).</summary>
        public double Temperature { get; set; } = 293.15;
        /// <summary>Heat flux in W/m^2 (HeatFlux mode).</summary>
        public double HeatFlux { get; set; }

        // ---- Porous (vegetation / louvers) ----
        public double LeafAreaDensity { get; set; }
        public double PorousResistance { get; set; }

        // ---- Opening / vent ----
        /// <summary>Opening behaviour: "inlet", "outlet", or "pressure".</summary>
        public string OpeningType { get; set; }

        /// <summary>Escape hatch for engine-specific extras without changing the contract.</summary>
        public Dictionary<string, object> Extra { get; } = new Dictionary<string, object>();

        public override string ToString()
            => $"BoundaryCondition({Kind}{(string.IsNullOrEmpty(Name) ? "" : ", " + Name)})";
    }
}
