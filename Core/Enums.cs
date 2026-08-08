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

    /// <summary>
    /// How an engine arrives at a steady answer. A RANS code iterates to a steady state and
    /// judges it by residual drop; a lattice-Boltzmann code is inherently transient and can
    /// only produce the equivalent by averaging a window once the start-up has washed out.
    /// The distinction has to be explicit, because the two are not the same number.
    /// </summary>
    public enum SteadyStrategy
    {
        SteadyState = 0,
        TimeAveraged = 1,
    }

    /// <summary>
    /// How much trust a result carries. Engines that cannot represent aerodynamic roughness
    /// or resolve the near-wall layer produce useful comparative pictures but not numbers
    /// to certify a comfort criterion against, and results say so rather than implying it.
    /// </summary>
    public enum FidelityTier
    {
        /// <summary>Qualitative: flow patterns and relative comparisons only.</summary>
        Preview = 0,
        /// <summary>Quantitative, subject to the usual meshing and turbulence caveats.</summary>
        Engineering = 1,
    }

    /// <summary>
    /// How an engine turns the domain into cells. The choice is not a detail: a body-fitted
    /// mesh can refine where it matters, while a uniform lattice has to resolve the whole
    /// domain at the finest size it needs anywhere, which is where its cost comes from.
    /// </summary>
    public enum DiscretizationStrategy
    {
        /// <summary>Body-fitted unstructured cells (blockMesh plus snappyHexMesh).</summary>
        BodyFittedUnstructured = 0,
        /// <summary>One cell size everywhere, geometry voxelized into it.</summary>
        UniformLattice = 1,
        /// <summary>Cartesian lattice with locally refined blocks.</summary>
        RefinedLattice = 2,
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
