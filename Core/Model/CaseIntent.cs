using System.Collections.Generic;
using Rhino.Geometry;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// Physical properties of the fluid, in SI. Every engine needs these; the ones that
    /// solve in lattice units convert them through a scaling policy rather than receiving
    /// them pre-scaled.
    /// </summary>
    public sealed class FluidProperties
    {
        /// <summary>Kinematic viscosity in m^2/s. Air at 20 C.</summary>
        public double KinematicViscosity { get; set; } = 1.5e-5;

        /// <summary>Density in kg/m^3. Air at 20 C and sea level.</summary>
        public double Density { get; set; } = 1.225;

        /// <summary>Thermal expansion coefficient beta in 1/K (Boussinesq).</summary>
        public double ThermalExpansion { get; set; } = 3.43e-3;

        /// <summary>Reference temperature in K.</summary>
        public double ReferenceTemperature { get; set; } = 293.15;

        /// <summary>Gravitational acceleration in m/s^2, acting along -Z.</summary>
        public double Gravity { get; set; } = 9.81;

        public FluidProperties Duplicate() => (FluidProperties)MemberwiseClone();

        public override string ToString()
            => $"FluidProperties(nu {KinematicViscosity:0.0e0}, rho {Density:0.###})";
    }

    /// <summary>
    /// What physical question is being asked, and how a steady answer is to be obtained.
    /// The second part is not a formality: on a transient engine "steady" means averaging a
    /// window after the start-up transient has left the domain, and the window has to be
    /// long enough to be a mean rather than a snapshot.
    /// </summary>
    public sealed class StudyIntent
    {
        public StudyType Type { get; set; } = StudyType.SteadyWind;

        public TurbulenceModel Turbulence { get; set; } = TurbulenceModel.KOmegaSst;

        /// <summary>Numerical scheme preset: "robust", "balanced", or "accurate".</summary>
        public string SchemePreset { get; set; } = "balanced";

        /// <summary>How the engine realizes a steady answer. Set by the provider's capabilities.</summary>
        public SteadyStrategy SteadyStrategy { get; set; } = SteadyStrategy.SteadyState;

        /// <summary>
        /// Physical time to simulate, in seconds. Required for the transient and
        /// time-averaged paths; ignored by a steady-state solve. Null lets the provider
        /// derive it from domain size and reference speed (a few flow-through times).
        /// </summary>
        public double? PhysicalDuration { get; set; }

        /// <summary>
        /// Fraction of the run discarded before averaging starts, letting the initial
        /// transient convect out. Half the run is the usual conservative choice.
        /// </summary>
        public double WashoutFraction { get; set; } = 0.5;

        /// <summary>True when results are only meaningful as a mean over a window.</summary>
        public bool RequiresTimeAveraging
            => SteadyStrategy == SteadyStrategy.TimeAveraged &&
               (Type == StudyType.SteadyWind || Type == StudyType.Buoyancy);

        /// <summary>
        /// Physical duration to simulate, falling back to the time it takes the flow to
        /// cross the domain a few times when the caller has not said.
        /// </summary>
        public double ResolveDuration(double domainStreamwiseLength, double referenceSpeed)
        {
            if (PhysicalDuration.HasValue && PhysicalDuration.Value > 0)
                return PhysicalDuration.Value;

            if (domainStreamwiseLength <= 0 || referenceSpeed <= 0)
                return 60.0;

            // Three flow-through times to establish the field, then as much again to
            // average over: short enough to stay usable, long enough to mean something.
            var flowThrough = domainStreamwiseLength / referenceSpeed;
            return flowThrough * 6.0;
        }

        public StudyIntent Duplicate() => (StudyIntent)MemberwiseClone();

        public override string ToString()
            => $"StudyIntent({Type}, {Turbulence}, {SteadyStrategy})";
    }

    /// <summary>What to read back, and how many snapshots the run should leave behind.</summary>
    public sealed class OutputRequest
    {
        public List<CanonicalField> Fields { get; } = new List<CanonicalField>();

        /// <summary>
        /// Snapshots written across the run. One is enough for a steady solve; averaging
        /// needs enough of them to form a mean over the post-washout window.
        /// </summary>
        public int SnapshotCount { get; set; } = 1;

        public static OutputRequest Default()
        {
            var request = new OutputRequest();
            request.Fields.Add(CanonicalField.Velocity);
            request.Fields.Add(CanonicalField.PressureGauge);
            return request;
        }

        public OutputRequest Duplicate()
        {
            var copy = new OutputRequest { SnapshotCount = SnapshotCount };
            copy.Fields.AddRange(Fields);
            return copy;
        }

        public override string ToString()
            => $"OutputRequest({Fields.Count} fields, {SnapshotCount} snapshots)";
    }

    /// <summary>
    /// Everything a case is, stated without reference to how any engine realizes it: the
    /// air volume, the geometry in it, what the boundaries mean, what the fluid is, how
    /// finely to resolve it, what question is being asked, and what to read back.
    ///
    /// This is the contract between the canvas and the engines. A provider turns it into a
    /// discretization plan, a unit system, and case artifacts; nothing above this line knows
    /// whether those artifacts are OpenFOAM dictionaries or generated C++.
    /// </summary>
    public sealed class CaseIntent
    {
        /// <summary>Root project directory under which the case folder is created.</summary>
        public string ProjectDirectory { get; set; }

        /// <summary>Case name (becomes the case sub-folder).</summary>
        public string Name { get; set; } = "case";

        /// <summary>Which backend is being asked to realize this intent.</summary>
        public SolverEngine Engine { get; set; } = SolverEngine.OpenFoam;

        public AeroDomain Domain { get; set; }

        /// <summary>Buildings, terrain and context the flow has to go around.</summary>
        public List<GeometryBase> Geometry { get; } = new List<GeometryBase>();

        public List<BoundaryCondition> Boundaries { get; } = new List<BoundaryCondition>();

        public FluidProperties Fluid { get; set; } = new FluidProperties();

        public ResolutionIntent Resolution { get; set; }

        public StudyIntent Study { get; set; } = new StudyIntent();

        public OutputRequest Output { get; set; } = OutputRequest.Default();

        /// <summary>Compute budget: cores, GPU device, iteration ceiling.</summary>
        public RunConfig Run { get; set; } = new RunConfig();

        /// <summary>Engine-specific overrides that do not belong in the neutral contract.</summary>
        public AeroSettings Advanced { get; set; }

        /// <summary>
        /// The inflow condition driving the case, if there is one. Reference speed and
        /// direction are needed for unit scaling and for deciding which domain face is the
        /// inlet, so both the planner and the boundary resolver look for it.
        /// </summary>
        public BoundaryCondition PrimaryInflow()
        {
            foreach (var bc in Boundaries)
            {
                if (bc == null) continue;
                if (bc.Kind == BoundaryKind.AblInflow || bc.Kind == BoundaryKind.UniformInflow)
                    return bc;
            }
            return null;
        }

        /// <summary>Reference speed of the driving inflow, or 0 when the case has none.</summary>
        public double ReferenceSpeed()
        {
            var inflow = PrimaryInflow();
            return inflow?.ReferenceSpeed ?? 0.0;
        }

        public override string ToString()
            => $"CaseIntent({Name}, {Engine}, {Study?.Type}, {Boundaries.Count} boundaries)";
    }
}
