using System.Collections.Generic;
using AeroGH.Core;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// What OpenFOAM calls each quantity.
    ///
    /// Two entries deserve a note. Pressure in the incompressible solvers is kinematic
    /// (p/rho, in m^2/s^2) rather than Pa, so it is not the same number another engine
    /// would call pressure. Density is not stored at all, because the incompressible
    /// formulation has no use for it.
    /// </summary>
    internal sealed class OpenFoamFieldVocabulary : IFieldVocabulary
    {
        public static readonly OpenFoamFieldVocabulary Instance = new OpenFoamFieldVocabulary();

        private static readonly Dictionary<CanonicalField, FieldBinding> Bindings =
            new Dictionary<CanonicalField, FieldBinding>
            {
                [CanonicalField.Velocity] = new FieldBinding
                {
                    Canonical = CanonicalField.Velocity,
                    EngineFieldName = "U",
                    IsVector = true,
                },
                [CanonicalField.PressureGauge] = new FieldBinding
                {
                    Canonical = CanonicalField.PressureGauge,
                    EngineFieldName = "p",
                    IsVector = false,
                    DerivationNote = "kinematic pressure p/rho in m^2/s^2, as the incompressible solvers store it",
                },
                [CanonicalField.TurbulentKineticEnergy] = new FieldBinding
                {
                    Canonical = CanonicalField.TurbulentKineticEnergy,
                    EngineFieldName = "k",
                },
                [CanonicalField.DissipationRate] = new FieldBinding
                {
                    Canonical = CanonicalField.DissipationRate,
                    EngineFieldName = "epsilon",
                },
                [CanonicalField.SpecificDissipation] = new FieldBinding
                {
                    Canonical = CanonicalField.SpecificDissipation,
                    EngineFieldName = "omega",
                },
                [CanonicalField.TurbulentViscosity] = new FieldBinding
                {
                    Canonical = CanonicalField.TurbulentViscosity,
                    EngineFieldName = "nut",
                },
                [CanonicalField.Temperature] = new FieldBinding
                {
                    Canonical = CanonicalField.Temperature,
                    EngineFieldName = "T",
                },
            };

        public IEnumerable<CanonicalField> Supported => Bindings.Keys;

        public bool TryResolve(CanonicalField field, out FieldBinding binding)
            => Bindings.TryGetValue(field, out binding);

        public bool TryInterpret(string engineFieldName, out CanonicalField canonical)
        {
            canonical = CanonicalField.Velocity;
            if (string.IsNullOrWhiteSpace(engineFieldName)) return false;

            switch (engineFieldName.Trim().ToUpperInvariant())
            {
                case "U": canonical = CanonicalField.Velocity; return true;
                case "P": canonical = CanonicalField.PressureGauge; return true;
                case "K": canonical = CanonicalField.TurbulentKineticEnergy; return true;
                case "EPSILON": canonical = CanonicalField.DissipationRate; return true;
                case "OMEGA": canonical = CanonicalField.SpecificDissipation; return true;
                case "T": canonical = CanonicalField.Temperature; return true;
                case "NUT": canonical = CanonicalField.TurbulentViscosity; return true;
                default: return false;
            }
        }
    }
}
