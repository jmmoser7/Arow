namespace AeroGH.Core.Model
{
    /// <summary>
    /// Engine-agnostic solver configuration: which engine, turbulence closure, and
    /// numerical scheme preset to use. Advanced numerics ride on <see cref="Advanced"/>.
    /// </summary>
    public sealed class SolverConfig
    {
        public SolverEngine Engine { get; set; } = SolverEngine.OpenFoam;

        public StudyType Study { get; set; } = StudyType.SteadyWind;

        public TurbulenceModel Turbulence { get; set; } = TurbulenceModel.KOmegaSst;

        /// <summary>Numerical scheme preset: "robust", "balanced", or "accurate".</summary>
        public string SchemePreset { get; set; } = "balanced";

        // ---- Fluid properties ----
        /// <summary>Kinematic viscosity in m^2/s. Air at 20 C.</summary>
        public double KinematicViscosity { get; set; } = 1.5e-5;

        /// <summary>Density in kg/m^3. Air at 20 C and sea level.</summary>
        public double Density { get; set; } = 1.225;

        // ---- Buoyancy parameters (Study == Buoyancy / NaturalVentilation) ----
        /// <summary>Gravity vector magnitude direction is -Z by default (m/s^2).</summary>
        public double Gravity { get; set; } = 9.81;
        /// <summary>Reference temperature in Kelvin for the Boussinesq approximation.</summary>
        public double ReferenceTemperature { get; set; } = 293.15;
        /// <summary>Thermal expansion coefficient beta (1/K).</summary>
        public double ThermalExpansion { get; set; } = 3.43e-3;

        /// <summary>Advanced numerics (fvSolution/fvSchemes overrides, relaxation factors, LBM tau, etc.).</summary>
        public AeroSettings Advanced { get; set; }

        public SolverConfig Duplicate() => (SolverConfig)MemberwiseClone();

        public override string ToString()
            => $"SolverConfig({Engine}, {Study}, {Turbulence}, {SchemePreset})";
    }
}
