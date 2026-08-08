using System;
using System.Collections.Generic;
using System.Linq;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Core
{
    /// <summary>One of the six faces of the domain box, named in the domain's own frame.</summary>
    public enum DomainFace
    {
        XMin = 0,
        XMax = 1,
        YMin = 2,
        YMax = 3,
        ZMin = 4,
        ZMax = 5,
    }

    /// <summary>
    /// Where a boundary lives, described geometrically rather than by an engine's naming.
    /// A finite-volume code turns a face into a named mesh patch; a lattice code turns the
    /// same face into a predicate over cell indices. Both need to be told the same thing.
    /// </summary>
    public enum RegionKind
    {
        /// <summary>The domain face the wind blows into.</summary>
        InflowFace = 0,
        /// <summary>The domain face the wind leaves through.</summary>
        OutflowFace = 1,
        /// <summary>A vertical domain face parallel to the flow.</summary>
        LateralFace = 2,
        /// <summary>The domain ceiling.</summary>
        TopFace = 3,
        /// <summary>The domain floor.</summary>
        Ground = 4,
        /// <summary>The immersed geometry (buildings, terrain) as a whole.</summary>
        GeometrySurface = 5,
        /// <summary>A user-supplied set of surfaces inside the domain.</summary>
        ExplicitSurfaces = 6,
        /// <summary>A user-supplied volume (porous zone).</summary>
        Volume = 7,
    }

    /// <summary>The geometric extent a boundary condition applies to.</summary>
    public sealed class BoundaryRegion
    {
        public RegionKind Kind { get; set; }

        /// <summary>Which domain face, for the face kinds. Null otherwise.</summary>
        public DomainFace? Face { get; set; }

        /// <summary>World-space outward normal of the face. Zero for non-face regions.</summary>
        public Vector3d OutwardNormal { get; set; }

        /// <summary>Surfaces, for <see cref="RegionKind.ExplicitSurfaces"/>.</summary>
        public List<GeometryBase> Surfaces { get; } = new List<GeometryBase>();

        public override string ToString()
            => Face.HasValue ? $"{Kind}({Face})" : Kind.ToString();
    }

    /// <summary>
    /// A boundary condition placed on a concrete region of the domain. <see cref="Source"/>
    /// is null when the region got a default treatment because the user supplied nothing for
    /// it, which engines distinguish from an explicit request.
    /// </summary>
    public sealed class ResolvedBoundary
    {
        public BoundaryRegion Region { get; set; }

        /// <summary>The user condition driving this region, or null if defaulted.</summary>
        public BoundaryCondition Source { get; set; }

        /// <summary>
        /// The effective role, whether it came from the user or from the region's default.
        /// </summary>
        public BoundaryKind Role
        {
            get
            {
                if (Source != null) return Source.Kind;
                switch (Region?.Kind)
                {
                    case RegionKind.InflowFace: return BoundaryKind.UniformInflow;
                    case RegionKind.OutflowFace: return BoundaryKind.Outlet;
                    case RegionKind.Ground: return BoundaryKind.Ground;
                    case RegionKind.GeometrySurface: return BoundaryKind.Wall;
                    default: return BoundaryKind.Slip;
                }
            }
        }

        public override string ToString() => $"ResolvedBoundary({Region}, {Role})";
    }

    /// <summary>
    /// The boundary conditions of a case, placed on the domain. Produced once by
    /// <see cref="BoundaryResolver"/> and consumed by every engine.
    /// </summary>
    public sealed class BoundaryLayout
    {
        /// <summary>
        /// Regions in a fixed order: the six domain faces in frame order, then the immersed
        /// geometry, then anything the user placed explicitly.
        /// </summary>
        public List<ResolvedBoundary> Regions { get; } = new List<ResolvedBoundary>();

        /// <summary>Unit vector the wind travels along, flattened to horizontal.</summary>
        public Vector3d FlowDirection { get; set; }

        public DomainFace InletFace { get; set; }
        public DomainFace OutletFace { get; set; }

        /// <summary>Conditions that could not be placed, with the reason. Surfaced as warnings.</summary>
        public List<string> Unplaced { get; } = new List<string>();

        public ResolvedBoundary ForFace(DomainFace face)
            => Regions.FirstOrDefault(r => r.Region?.Face == face);

        public ResolvedBoundary ForKind(RegionKind kind)
            => Regions.FirstOrDefault(r => r.Region?.Kind == kind);

        /// <summary>The condition driving the case, if any.</summary>
        public BoundaryCondition Inflow => ForKind(RegionKind.InflowFace)?.Source;
    }

    /// <summary>
    /// Decides which part of the domain each boundary condition applies to.
    ///
    /// This is engine-neutral on purpose. The rule that the inlet is the tunnel wall the
    /// wind blows into is physics, not OpenFOAM: it has to be reproduced identically by
    /// every backend or the same definition gives different answers depending on which
    /// engine happens to be wired up.
    /// </summary>
    public static class BoundaryResolver
    {
        /// <summary>
        /// Place the supplied conditions on the domain. Tunnel faces are assigned by role
        /// rather than by matching user geometry, because the faces are generated by the
        /// domain and never exist as user surfaces in the first place.
        /// </summary>
        public static BoundaryLayout Resolve(AeroDomain domain, IReadOnlyList<BoundaryCondition> boundaryConditions)
        {
            var conditions = boundaryConditions ?? (IReadOnlyList<BoundaryCondition>)Array.Empty<BoundaryCondition>();

            var inflow = conditions.FirstOrDefault(
                b => b != null && (b.Kind == BoundaryKind.AblInflow || b.Kind == BoundaryKind.UniformInflow));
            var outflow = conditions.FirstOrDefault(
                b => b != null && (b.Kind == BoundaryKind.Outlet || b.Kind == BoundaryKind.Opening));
            var ground = conditions.FirstOrDefault(b => b != null && b.Kind == BoundaryKind.Ground);
            var wall = conditions.FirstOrDefault(b => b != null && b.Kind == BoundaryKind.Wall);

            var flow = inflow != null ? FlowDirection(inflow) : new Vector3d(0, -1, 0);
            flow.Z = 0;
            flow = GeometryMath.Normalized(flow, new Vector3d(0, -1, 0));

            // The domain box is written in the domain's own frame, so its side faces are
            // perpendicular to *that* frame's axes, not the world's. Reading these normals
            // off the world axes puts the inlet on a side wall of any rotated tunnel, which
            // a solver happily accepts: the fixed inflow is then tangential to its patch
            // and no air ever enters the domain.
            var oriented = domain != null && domain.IsOriented;
            var axisX = oriented ? domain.Frame.Value.XAxis : Vector3d.XAxis;
            var axisY = oriented ? domain.Frame.Value.YAxis : Vector3d.YAxis;
            var axisZ = oriented ? domain.Frame.Value.ZAxis : Vector3d.ZAxis;

            var sides = new[]
            {
                new { Face = DomainFace.XMin, Normal = -axisX },
                new { Face = DomainFace.XMax, Normal = axisX },
                new { Face = DomainFace.YMin, Normal = -axisY },
                new { Face = DomainFace.YMax, Normal = axisY },
            };

            // Wind enters where the outward normal opposes the flow and leaves where it aligns.
            var inletFace = sides.OrderBy(s => s.Normal * flow).First().Face;
            var outletFace = sides.OrderByDescending(s => s.Normal * flow).First().Face;

            var layout = new BoundaryLayout
            {
                FlowDirection = flow,
                InletFace = inletFace,
                OutletFace = outletFace,
            };

            foreach (var side in sides)
            {
                var isInlet = side.Face == inletFace;
                var isOutlet = side.Face == outletFace;

                layout.Regions.Add(new ResolvedBoundary
                {
                    Region = new BoundaryRegion
                    {
                        Kind = isInlet ? RegionKind.InflowFace
                             : isOutlet ? RegionKind.OutflowFace
                             : RegionKind.LateralFace,
                        Face = side.Face,
                        OutwardNormal = side.Normal,
                    },
                    Source = isInlet ? inflow : (isOutlet ? outflow : null),
                });
            }

            layout.Regions.Add(new ResolvedBoundary
            {
                Region = new BoundaryRegion
                {
                    Kind = RegionKind.Ground,
                    Face = DomainFace.ZMin,
                    OutwardNormal = -axisZ,
                },
                Source = ground,
            });

            layout.Regions.Add(new ResolvedBoundary
            {
                Region = new BoundaryRegion
                {
                    Kind = RegionKind.TopFace,
                    Face = DomainFace.ZMax,
                    OutwardNormal = axisZ,
                },
                Source = null,
            });

            layout.Regions.Add(new ResolvedBoundary
            {
                Region = new BoundaryRegion { Kind = RegionKind.GeometrySurface },
                Source = wall,
            });

            AddExplicitRegions(layout, conditions, inflow, outflow, ground, wall);

            return layout;
        }

        /// <summary>
        /// Conditions the user attached to their own surfaces or volumes rather than to a
        /// tunnel face. These are carried through so an engine can either honour them or say
        /// out loud that it dropped them, instead of silently ignoring them.
        /// </summary>
        private static void AddExplicitRegions(
            BoundaryLayout layout,
            IReadOnlyList<BoundaryCondition> conditions,
            BoundaryCondition inflow,
            BoundaryCondition outflow,
            BoundaryCondition ground,
            BoundaryCondition wall)
        {
            foreach (var bc in conditions)
            {
                if (bc == null) continue;
                if (ReferenceEquals(bc, inflow) || ReferenceEquals(bc, outflow) ||
                    ReferenceEquals(bc, ground) || ReferenceEquals(bc, wall))
                    continue;

                var kind = bc.Kind == BoundaryKind.Porous ? RegionKind.Volume : RegionKind.ExplicitSurfaces;
                var region = new BoundaryRegion { Kind = kind };
                region.Surfaces.AddRange(bc.Surfaces);

                layout.Regions.Add(new ResolvedBoundary { Region = region, Source = bc });
            }
        }

        /// <summary>The direction the wind travels, from an explicit vector or a compass bearing.</summary>
        public static Vector3d FlowDirection(BoundaryCondition bc)
        {
            if (bc == null)
                return new Vector3d(0, -1, 0);
            if (bc.Direction.HasValue && bc.Direction.Value.Length > 1e-9)
                return bc.Direction.Value;
            return MeteorologicalDirectionVector(bc.DirectionDegrees);
        }

        /// <summary>
        /// Meteorological convention: the angle names where the wind comes *from*, measured
        /// clockwise from North, so the travel vector points the opposite way.
        /// </summary>
        public static Vector3d MeteorologicalDirectionVector(double directionDegrees)
        {
            var rad = directionDegrees * Math.PI / 180.0;
            return new Vector3d(-Math.Sin(rad), -Math.Cos(rad), 0);
        }

        /// <summary>The inflow velocity vector: travel direction scaled by reference speed.</summary>
        public static Vector3d InletVelocity(BoundaryCondition bc)
        {
            var dir = FlowDirection(bc);
            GeometryMath.TryNormalize(ref dir);
            return dir * (bc?.ReferenceSpeed ?? 0.0);
        }
    }
}
