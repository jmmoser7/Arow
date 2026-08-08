using System;
using System.Collections.Generic;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// The unit system a solve runs in, and the conversions between it and SI.
    ///
    /// A finite-volume code solves in SI and this is an identity. A lattice-Boltzmann code
    /// does not: it solves in lattice units where the cell is 1 and the time step is 1, and
    /// the physics only matches if the conversion is chosen so the Reynolds number carries
    /// across. That choice is constrained - the lattice velocity has to stay well below the
    /// lattice speed of sound and the relaxation time has to stay above 1/2 - so it is a
    /// decision the case has to record and report, not an implementation detail.
    /// </summary>
    public sealed class Scaling
    {
        /// <summary>True when the engine solves directly in SI and no conversion happens.</summary>
        public bool IsIdentity { get; set; }

        /// <summary>Cell size in metres.</summary>
        public double Dx { get; set; }

        /// <summary>Physical seconds per solver step. Zero when the solve is not time-accurate.</summary>
        public double Dt { get; set; }

        /// <summary>Reference speed in m/s the conversion was anchored to.</summary>
        public double ReferenceVelocity { get; set; }

        /// <summary>Reference speed expressed in lattice units. Identity systems repeat the SI value.</summary>
        public double LatticeVelocity { get; set; }

        /// <summary>Kinematic viscosity in lattice units.</summary>
        public double LatticeViscosity { get; set; }

        /// <summary>BGK relaxation time. NaN for a non-lattice engine.</summary>
        public double Tau { get; set; } = double.NaN;

        /// <summary>Lattice Mach number. NaN for a non-lattice engine.</summary>
        public double Mach { get; set; } = double.NaN;

        /// <summary>Stability and accuracy advisories raised while choosing the conversion.</summary>
        public List<string> Warnings { get; } = new List<string>();

        /// <summary>Convert a speed from lattice units to m/s.</summary>
        public double ToPhysicalVelocity(double lattice)
        {
            if (IsIdentity || LatticeVelocity <= 0) return lattice;
            return lattice * (ReferenceVelocity / LatticeVelocity);
        }

        /// <summary>Convert a speed from m/s to lattice units.</summary>
        public double ToLatticeVelocity(double physical)
        {
            if (IsIdentity || ReferenceVelocity <= 0) return physical;
            return physical * (LatticeVelocity / ReferenceVelocity);
        }

        /// <summary>Physical seconds elapsed after a number of solver steps.</summary>
        public double PhysicalTime(long steps) => Dt > 0 ? steps * Dt : steps;

        /// <summary>Solver steps needed to cover a span of physical seconds.</summary>
        public long StepsFor(double seconds)
        {
            if (Dt <= 0 || seconds <= 0) return 0;
            return (long)Math.Ceiling(seconds / Dt);
        }

        public override string ToString()
            => IsIdentity
                ? $"Scaling(SI, dx {Dx:0.###} m)"
                : $"Scaling(lattice, dx {Dx:0.###} m, dt {Dt:0.###e0} s, tau {Tau:0.####}, Ma {Mach:0.###})";
    }

    /// <summary>
    /// Chooses the unit system for a case. Providers own their policy because the
    /// constraints differ: an SI solver has none, a lattice solver has several that
    /// interact.
    /// </summary>
    public interface IScalingPolicy
    {
        /// <summary>Resolve the unit system for a case discretized at the given cell size.</summary>
        Scaling Resolve(CaseIntent intent, double cellSize);
    }

    /// <summary>Pass-through for engines that solve in SI.</summary>
    public sealed class IdentityScaling : IScalingPolicy
    {
        public Scaling Resolve(CaseIntent intent, double cellSize)
        {
            var reference = intent?.ReferenceSpeed() ?? 0.0;
            return new Scaling
            {
                IsIdentity = true,
                Dx = cellSize,
                Dt = 0.0,
                ReferenceVelocity = reference,
                LatticeVelocity = reference,
                LatticeViscosity = intent?.Fluid?.KinematicViscosity ?? 1.5e-5,
            };
        }
    }

    /// <summary>
    /// Lattice-Boltzmann non-dimensionalization.
    ///
    /// Anchoring on the cell size and a target lattice velocity fixes everything else:
    /// the time step follows from dt = (u_lattice / u_physical) * dx, the lattice viscosity
    /// from nu_lattice = nu_physical * dt / dx^2, and the relaxation time from
    /// tau = 3 * nu_lattice + 1/2. This is why resolution and time step cannot be dialled
    /// independently on these engines the way they can on a finite-volume solver.
    ///
    /// At building scale and atmospheric viscosity the lattice viscosity lands within a
    /// rounding error of zero, which puts tau on the stability limit. That is not a bug in
    /// the arithmetic - it is the reason these codes need a subgrid model to run urban
    /// cases at all - so it is reported rather than silently corrected.
    /// </summary>
    public sealed class LatticeScaling : IScalingPolicy
    {
        /// <summary>Lattice speed of sound for the standard D3Q19 lattice, 1/sqrt(3).</summary>
        public const double LatticeSpeedOfSound = 0.5773502691896258;

        /// <summary>Relaxation time below which BGK collision is unstable.</summary>
        public const double MinimumStableTau = 0.5;

        /// <summary>
        /// Reference speed in lattice units. Lower is more accurate and more stable but
        /// costs proportionally more time steps for the same physical duration.
        /// </summary>
        public double TargetLatticeVelocity { get; set; } = 0.05;

        public Scaling Resolve(CaseIntent intent, double cellSize)
        {
            var nuPhysical = Math.Max(intent?.Fluid?.KinematicViscosity ?? 1.5e-5, 1e-12);
            var uPhysical = intent?.ReferenceSpeed() ?? 0.0;
            var uLattice = Math.Max(TargetLatticeVelocity, 1e-6);

            var scaling = new Scaling
            {
                IsIdentity = false,
                Dx = cellSize,
                ReferenceVelocity = uPhysical,
                LatticeVelocity = uLattice,
            };

            if (cellSize <= 0)
            {
                scaling.Warnings.Add("Cell size is not set, so no unit conversion could be derived.");
                return scaling;
            }

            if (uPhysical <= 0)
            {
                scaling.Warnings.Add(
                    "No inflow speed was supplied, so lattice units could not be anchored to the physics. " +
                    "Connect an inflow condition.");
                return scaling;
            }

            scaling.Dt = uLattice / uPhysical * cellSize;
            scaling.LatticeViscosity = nuPhysical * scaling.Dt / (cellSize * cellSize);
            scaling.Tau = 3.0 * scaling.LatticeViscosity + 0.5;
            scaling.Mach = uLattice / LatticeSpeedOfSound;

            AddStabilityWarnings(scaling, cellSize, uPhysical, nuPhysical);
            return scaling;
        }

        private static void AddStabilityWarnings(Scaling scaling, double cellSize, double uPhysical, double nuPhysical)
        {
            // The cell Reynolds number is how far the resolved scales are from the viscous
            // ones. Above a few hundred the collision operator has no physical dissipation
            // left to work with and a subgrid model is doing all of it.
            var cellReynolds = uPhysical * cellSize / nuPhysical;

            if (scaling.Tau - MinimumStableTau < 1e-3)
            {
                scaling.Warnings.Add(
                    $"Relaxation time is {scaling.Tau:0.######}, effectively at the stability limit of " +
                    $"{MinimumStableTau}. At this cell size ({cellSize:0.##} m) and speed ({uPhysical:0.#} m/s) " +
                    "the flow is far too under-resolved for molecular viscosity to matter, so the run depends " +
                    "entirely on the subgrid model. Expect a qualitative picture, not a validated number.");
            }
            else if (scaling.Tau > 3.0)
            {
                scaling.Warnings.Add(
                    $"Relaxation time is {scaling.Tau:0.###}, which is high enough that the lattice is " +
                    "over-damped and the results will be too viscous. Use a smaller cell or a lower " +
                    "target lattice velocity.");
            }

            if (scaling.Mach > 0.17)
            {
                scaling.Warnings.Add(
                    $"Lattice Mach number is {scaling.Mach:0.###}. Above about 0.17 the compressibility error " +
                    "of the method becomes visible in an incompressible case; lower the target lattice velocity.");
            }

            if (cellReynolds > 1000)
            {
                scaling.Warnings.Add(
                    $"Cell Reynolds number is {cellReynolds:N0}. The near-wall layer is not resolved at this " +
                    "cell size, so surface quantities and anything derived from them are indicative only.");
            }
        }
    }
}
