using System;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>
    /// The logarithmic atmospheric boundary layer profile, shared by every engine that has
    /// to impose an inflow. OpenFOAM can hand this to a built-in inlet condition; an engine
    /// with no such condition has to evaluate the profile per cell, so the formula belongs
    /// here rather than inside one writer.
    /// </summary>
    public static class AblProfile
    {
        /// <summary>Von Karman constant.</summary>
        public const double VonKarman = 0.4;

        /// <summary>
        /// Friction velocity u* from the reference speed at the reference height:
        /// u* = kappa * Uref / ln(zref / z0).
        /// </summary>
        public static double FrictionVelocity(BoundaryCondition bc)
        {
            if (bc == null) return 0.0;
            var u = Math.Max(bc.ReferenceSpeed, 0.1);
            var z = Math.Max(bc.ReferenceHeight, 1.0);
            var z0 = Math.Max(bc.RoughnessZ0, 1e-4);
            return VonKarman * u / Math.Log(z / z0);
        }

        /// <summary>
        /// Speed at a height above ground. Below the roughness length the log law goes
        /// negative, so the profile is clamped to zero there.
        /// </summary>
        public static double SpeedAt(BoundaryCondition bc, double heightAboveGround)
        {
            if (bc == null) return 0.0;

            if (bc.Kind != BoundaryKind.AblInflow)
                return bc.ReferenceSpeed;

            var z0 = Math.Max(bc.RoughnessZ0, 1e-4);
            if (heightAboveGround <= z0)
                return 0.0;

            var uStar = FrictionVelocity(bc);
            return Math.Max(uStar / VonKarman * Math.Log(heightAboveGround / z0), 0.0);
        }

        /// <summary>Turbulent kinetic energy from the friction velocity: k = 1.5 * u*^2.</summary>
        public static double TurbulentKineticEnergy(BoundaryCondition bc)
        {
            var uStar = FrictionVelocity(bc);
            return 1.5 * uStar * uStar;
        }
    }
}
