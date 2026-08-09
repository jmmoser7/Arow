namespace AeroGH.Core
{
    /// <summary>CFD backend that fulfills an <see cref="ISolverProvider"/>.</summary>
    public enum SolverEngine
    {
        /// <summary>OpenFOAM RANS (simpleFoam / buoyant*Foam) - validated baseline.</summary>
        OpenFoam = 0,

        /// <summary>OpenLB lattice-Boltzmann (GPLv2, CUDA) - fast track (Stage 2).</summary>
        OpenLb = 1,

        /// <summary>FluidX3D lattice-Boltzmann (OpenCL, all GPU vendors) - fast track (Stage 2).</summary>
        FluidX3D = 2,

        /// <summary>Fast Fluid Dynamics (GH_Wind-style) - indicative-only preview.</summary>
        Ffd = 3,
    }

    /// <summary>Physical/numerical category of a simulation case.</summary>
    public enum StudyType
    {
        SteadyWind = 0,
        TransientWind = 1,
        Buoyancy = 2,
        NaturalVentilation = 3,
    }

    /// <summary>Shape of the auto-generated CFD domain.</summary>
    public enum DomainKind
    {
        Box = 0,
        Cylindrical = 1,
        Terrain = 2,
        Interior = 3,
    }

    /// <summary>Patch/boundary semantics applied to a surface set.</summary>
    public enum BoundaryKind
    {
        AblInflow = 0,
        UniformInflow = 1,
        Outlet = 2,
        Wall = 3,
        Slip = 4,
        Symmetry = 5,
        Ground = 6,
        Thermal = 7,
        Porous = 8,
        Opening = 9,
    }

    /// <summary>Turbulence closure for the RANS/LES track.</summary>
    public enum TurbulenceModel
    {
        Laminar = 0,
        KEpsilon = 1,
        KOmegaSst = 2,
        RealizableKEpsilon = 3,
        LesSmagorinsky = 4,
    }

    /// <summary>How a thermal boundary value is interpreted.</summary>
    public enum ThermalBoundaryMode
    {
        FixedTemperature = 0,
        HeatFlux = 1,
        Adiabatic = 2,
    }

    /// <summary>Known CFD field names (string field names remain valid for custom fields).</summary>
    public enum FieldKind
    {
        Velocity = 0,   // U
        Pressure = 1,   // p
        TurbulentKineticEnergy = 2, // k
        DissipationRate = 3, // epsilon
        SpecificDissipation = 4, // omega
        Temperature = 5, // T
        TurbulentViscosity = 6, // nut
        AgeOfAir = 7,
    }

    /// <summary>Pedestrian wind-comfort classification standard.</summary>
    public enum ComfortCriterion
    {
        Lawson = 0,
        Nen8100 = 1,
        Davenport = 2,
    }

    /// <summary>
    /// Disclosure tier for a component input. Primary inputs are always visible;
    /// Optional inputs are hidden by default and toggled via the right-click menu.
    /// </summary>
    public enum InputTier
    {
        Primary = 0,
        Optional = 1,
    }

    /// <summary>
    /// Disclosure tier for a component output. Primary outputs are always visible;
    /// Optional outputs are hidden by default and toggled via the right-click menu.
    /// </summary>
    public enum OutputTier
    {
        Primary = 0,
        Optional = 1,
    }

    /// <summary>Overall convergence verdict produced by the convergence inspector.</summary>
    public enum ConvergenceVerdict
    {
        Unknown = 0,
        Converged = 1,
        Converging = 2,
        Stalled = 3,
        Diverged = 4,
    }
}
