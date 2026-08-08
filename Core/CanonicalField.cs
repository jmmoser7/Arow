using System;
using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core
{
    /// <summary>
    /// Engine-neutral name for a physical quantity. Engines store fields under their own
    /// names ("U" in OpenFOAM, "u" in FluidX3D) and some do not store a quantity at all:
    /// a lattice-Boltzmann code carries density, and pressure has to be derived from it.
    /// Components ask for the quantity; the engine's vocabulary resolves the rest.
    /// </summary>
    public enum CanonicalField
    {
        Velocity = 0,
        /// <summary>Gauge (relative) pressure. Kinematic in incompressible OpenFOAM, derived from density in LBM.</summary>
        PressureGauge = 1,
        Density = 2,
        Temperature = 3,
        TurbulentKineticEnergy = 4,
        DissipationRate = 5,
        SpecificDissipation = 6,
        TurbulentViscosity = 7,
        AgeOfAir = 8,
    }

    /// <summary>Whether a field is one moment in time or a mean over a window.</summary>
    public enum FieldAveraging
    {
        Instantaneous = 0,
        TimeMean = 1,
    }

    /// <summary>
    /// How to obtain one canonical quantity from a particular engine: which field to read,
    /// and what to do to the numbers afterwards. A conversion of null means the stored
    /// values are already the quantity in SI.
    /// </summary>
    public sealed class FieldBinding
    {
        public CanonicalField Canonical { get; set; }

        /// <summary>The field name as the engine stores it.</summary>
        public string EngineFieldName { get; set; }

        public bool IsVector { get; set; }

        /// <summary>Applied to each stored scalar to get SI. Null when none is needed.</summary>
        public Func<double, double> ConvertScalar { get; set; }

        /// <summary>Applied to each stored vector to get SI. Null when none is needed.</summary>
        public Func<Vector3d, Vector3d> ConvertVector { get; set; }

        /// <summary>
        /// Set when the quantity is not stored directly. Carried onto the result so a
        /// derived number is never mistaken for a measured one.
        /// </summary>
        public string DerivationNote { get; set; }

        public double ApplyScalar(double raw) => ConvertScalar == null ? raw : ConvertScalar(raw);

        public Vector3d ApplyVector(Vector3d raw) => ConvertVector == null ? raw : ConvertVector(raw);

        public override string ToString()
            => $"FieldBinding({Canonical} <- {EngineFieldName}{(DerivationNote == null ? "" : ", derived")})";
    }

    /// <summary>
    /// The mapping between canonical quantities and one engine's field names. Every engine
    /// supplies one, which is what lets a Load Results component ask for "velocity" without
    /// knowing which backend produced the case.
    /// </summary>
    public interface IFieldVocabulary
    {
        /// <summary>Quantities this engine can produce.</summary>
        IEnumerable<CanonicalField> Supported { get; }

        /// <summary>How to read a quantity, or false if this engine cannot produce it.</summary>
        bool TryResolve(CanonicalField field, out FieldBinding binding);

        /// <summary>Which quantity an engine-native field name corresponds to, if any.</summary>
        bool TryInterpret(string engineFieldName, out CanonicalField canonical);
    }

    /// <summary>
    /// Parsing and display for canonical field names, so the text a user types on a
    /// component input means the same thing whichever engine is wired up.
    /// </summary>
    public static class CanonicalFields
    {
        /// <summary>
        /// Interpret user text as a quantity. Both the neutral names and the engine-native
        /// spellings are accepted, because existing definitions have "U" and "p" typed into
        /// them and those should keep working.
        /// </summary>
        public static bool TryParse(string text, out CanonicalField field)
        {
            field = CanonicalField.Velocity;
            if (string.IsNullOrWhiteSpace(text)) return false;

            switch (text.Trim().ToLowerInvariant())
            {
                case "u":
                case "vel":
                case "velocity":
                    field = CanonicalField.Velocity;
                    return true;
                case "p":
                case "pressure":
                case "pressuregauge":
                    field = CanonicalField.PressureGauge;
                    return true;
                case "rho":
                case "density":
                    field = CanonicalField.Density;
                    return true;
                case "t":
                case "temp":
                case "temperature":
                    field = CanonicalField.Temperature;
                    return true;
                case "k":
                case "tke":
                case "turbulentkineticenergy":
                    field = CanonicalField.TurbulentKineticEnergy;
                    return true;
                case "epsilon":
                case "dissipationrate":
                    field = CanonicalField.DissipationRate;
                    return true;
                case "omega":
                case "specificdissipation":
                    field = CanonicalField.SpecificDissipation;
                    return true;
                case "nut":
                case "turbulentviscosity":
                    field = CanonicalField.TurbulentViscosity;
                    return true;
                case "ageofair":
                case "age":
                    field = CanonicalField.AgeOfAir;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Short label for messages and legends.</summary>
        public static string Label(CanonicalField field)
        {
            switch (field)
            {
                case CanonicalField.Velocity: return "velocity";
                case CanonicalField.PressureGauge: return "pressure";
                case CanonicalField.Density: return "density";
                case CanonicalField.Temperature: return "temperature";
                case CanonicalField.TurbulentKineticEnergy: return "turbulent kinetic energy";
                case CanonicalField.DissipationRate: return "dissipation rate";
                case CanonicalField.SpecificDissipation: return "specific dissipation";
                case CanonicalField.TurbulentViscosity: return "turbulent viscosity";
                case CanonicalField.AgeOfAir: return "age of air";
                default: return field.ToString();
            }
        }
    }
}
