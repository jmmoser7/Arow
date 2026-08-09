using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Geometry
{
    /// <summary>
    /// Wind-tunnel box sized from geometry. Wind always enters at the upstream face of the
    /// domain (frame X is downwind). Clearance inputs are world/model units; when left
    /// unwired, COST 732 / AIJ multiples of building height are used as defaults.
    /// </summary>
    public class WindDomainBoxComponent : AeroComponentBase
    {
        // Auto defaults when a clearance is unwired, as multiples of building height H.
        private const double DefaultUpstreamH = 5.0;
        private const double DefaultDownstreamH = 15.0;
        private const double DefaultLateralH = 5.0;
        private const double DefaultTopH = 5.0;

        public WindDomainBoxComponent()
            : base("Wind Domain (Box)", "WindBox",
                   "Build a wind-tunnel box domain sized from building geometry. Wind enters at the upstream face.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to enclose.",
                               InputTier.Primary, GH_ParamAccess.list);

            inputs.AddPlane("Base Plane", "Pl",
                            "Site plane the tunnel is built on. Its normal is up; wind flows along " +
                            "its -Y (meteorological North = +Y on the plane). Rotating this plane " +
                            "rotates the domain Brep, the analysis region, and the wind vector — " +
                            "air always enters at the upstream face. Default is world XY.",
                            InputTier.Optional, Plane.WorldXY);

            inputs.AddNumber("Upstream", "Up",
                             "Clearance from the windward face to the inlet, in model units. " +
                             "Default 5x building height when unwired.",
                             InputTier.Optional);
            inputs.AddNumber("Downstream", "Dn",
                             "Clearance from the leeward face to the outlet, in model units. " +
                             "Default 15x building height when unwired.",
                             InputTier.Optional);
            inputs.AddNumber("Left", "L",
                             "Clearance to the left-hand side wall (looking downwind), in model units. " +
                             "Default 5x building height when unwired.",
                             InputTier.Optional);
            inputs.AddNumber("Right", "R",
                             "Clearance to the right-hand side wall (looking downwind), in model units. " +
                             "Default 5x building height when unwired.",
                             InputTier.Optional);
            inputs.AddNumber("Top", "T",
                             "Clearance from the tallest roof to the domain ceiling, in model units. " +
                             "Default 5x building height when unwired.",
                             InputTier.Optional);
            inputs.AddNumber("Below", "Bl",
                             "Depth below ground level, in model units. Normally 0.",
                             InputTier.Optional, 0.0);

            inputs.AddNumber("Ground Level", "GL",
                             "Elevation of the domain floor, measured along the base plane normal. " +
                             "Defaults to the lowest point of the geometry.",
                             InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Domain", "D", "Sized CFD domain.", () => new Param_AeroDomain());
            outputs.AddBrep("Domain Brep", "B", "Domain boundary as a Brep.",
                            InputTier.Optional);

            outputs.AddNumber("Blockage Ratio", "Bkg",
                              "Frontal area of the geometry over the inlet area. Best practice is below 3%.",
                              InputTier.Optional);
            outputs.AddText("Warnings", "W", "Non-fatal advisories.",
                            InputTier.Optional, GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Geometry"))
                return;

            var geometry = new List<GeometryBase>();
            if (!GeometryHelpers.TryCollectGeometry(da, this, "Geometry", geometry))
            {
                ReportUnusableInput("Geometry", "Geometry contained no Breps or Meshes to build a domain around.");
                return;
            }

            var basePlane = Plane.WorldXY;
            if (GetData(da, "Base Plane", ref basePlane) && !basePlane.IsValid)
            {
                ReportUnusableInput("Base Plane", "Base Plane is not a valid plane.");
                return;
            }

            // Wind always enters at the upstream face: direction 0 on the base plane means
            // air travels along -Y of that plane. Rotating the base plane therefore rotates
            // the Brep, the frame-aligned analysis region, and Frame.X (the analysis wind).
            var frame = GeometryHelpers.WindFrame(basePlane, 0.0);
            var local = GeometryHelpers.BoundsInFrame(geometry, frame);
            if (!local.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not compute geometry bounds.");
                return;
            }

            var groundLevel = GeometryHelpers.ReadOptionalNumber(this, da, "Ground Level", local.Min.Z);
            var buildingHeight = Math.Max(local.Max.Z - groundLevel, Rhino.RhinoMath.SqrtEpsilon);

            var upstream = Clearance(da, "Upstream", DefaultUpstreamH * buildingHeight);
            var downstream = Clearance(da, "Downstream", DefaultDownstreamH * buildingHeight);
            var left = Clearance(da, "Left", DefaultLateralH * buildingHeight);
            var right = Clearance(da, "Right", DefaultLateralH * buildingHeight);
            var top = Clearance(da, "Top", DefaultTopH * buildingHeight);
            var below = GeometryHelpers.ReadOptionalNumber(this, da, "Below", 0.0);

            var extentX = new Interval(local.Min.X - upstream, local.Max.X + downstream);
            var extentY = new Interval(local.Min.Y - left, local.Max.Y + right);
            var extentZ = new Interval(groundLevel - below, local.Max.Z + top);

            var box = new Box(frame, extentX, extentY, extentZ);
            if (!box.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    "The clearances produced a degenerate domain. Check for negative values.");
                return;
            }

            var domainBrep = box.ToBrep();
            var geomBounds = GeometryHelpers.CombinedBounds(geometry);

            var domainWidth = extentY.Length;
            var domainHeight = extentZ.Length;
            var frontalWidth = local.Max.Y - local.Min.Y;
            var frontalHeight = local.Max.Z - groundLevel;
            var blockage = frontalWidth * frontalHeight
                / Math.Max(domainWidth * domainHeight, Rhino.RhinoMath.ZeroTolerance);

            var domain = new AeroDomain
            {
                Kind = DomainKind.Box,
                Boundary = domainBrep,
                Bounds = domainBrep.GetBoundingBox(true),
                GeometryBounds = geomBounds,
                Frame = frame,
                LocalExtents = new[] { extentX, extentY, extentZ },
                GroundPlane = new Plane(frame.PointAt(0, 0, groundLevel), frame.ZAxis),
                BlockageRatio = blockage,
                BuildingHeight = buildingHeight,
                // World-unit clearances actually applied (for Domain Inspector).
                PaddingFactors = new[] { upstream, downstream, left, right, top, below },
            };

            GeometryHelpers.AppendBlockageWarning(blockage, domain.Warnings);
            GeometryHelpers.AppendDirectionalBlockageWarnings(
                frontalWidth / domainWidth, frontalHeight / domainHeight, domain.Warnings);
            GeometryHelpers.AppendOriginWarning(geomBounds, domain.Warnings);

            if (!GeometryHelpers.BoundsContain(domain.Bounds, geomBounds))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Domain does not enclose input geometry.");

            Message = $"H={buildingHeight:0.#} →({frame.XAxis.X:0.##},{frame.XAxis.Y:0.##},{frame.XAxis.Z:0.##})";

            SetData(da, "Domain", new GH_AeroDomain(domain));
            SetData(da, "Domain Brep", domainBrep);
            SetData(da, "Blockage Ratio", blockage);
            SetDataList(da, "Warnings", domain.Warnings);
        }

        /// <summary>Clearance in model units; falls back to the H-based default when unwired.</summary>
        private double Clearance(IGH_DataAccess da, string name, double defaultWorld)
            => GeometryHelpers.ReadOptionalNumber(this, da, name, defaultWorld);

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindDomainBox);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
