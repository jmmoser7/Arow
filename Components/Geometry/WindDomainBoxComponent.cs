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
    /// Wind-tunnel box sized from the guideline clearances in COST Action 732
    /// (Franke et al. 2007) and AIJ (Tominaga et al. 2008): 5H upstream, 15H downstream,
    /// 5H to each side and 5H above the tallest roof, with the ground as the domain floor
    /// and nothing below it. All six clearances are exposed so the trade between accuracy
    /// and cell count is a dial rather than a hidden constant.
    /// </summary>
    public class WindDomainBoxComponent : AeroComponentBase
    {
        // Guideline clearances in multiples of the building height H.
        private const double GuidelineUpstream = 5.0;
        private const double GuidelineDownstream = 15.0;
        private const double GuidelineLateral = 5.0;
        private const double GuidelineTop = 5.0;

        // AIJ accepts 10H downstream. Trimming the wake is the only clearance that can be
        // shortened without a large error, so "compact" trims that one and nothing else.
        private const double CompactDownstream = 10.0;

        public WindDomainBoxComponent()
            : base("Wind Domain (Box)", "WindBox",
                   "Build a wind-tunnel box domain sized from building geometry and best-practice clearances.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to enclose.",
                               InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Wind Direction", "Dir", "Meteorological wind direction in degrees (0 = from North).",
                             InputTier.Primary, 0.0);

            inputs.AddPlane("Base Plane", "Pl",
                            "Site plane the tunnel is built on. Its normal is 'up' and its Y axis is " +
                            "the datum for the wind angle. Default is world XY. Use this to align the " +
                            "domain to a rotated or tilted site rather than to the world axes.",
                            InputTier.Optional, Plane.WorldXY);

            inputs.AddText("Preset", "Pre",
                           "Guideline (COST 732: 5/15/5/5 H) or Compact (10H downstream, ~35% fewer cells). " +
                           "Any clearance you supply below overrides the preset.",
                           InputTier.Optional, "Guideline");

            inputs.AddNumber("Upstream", "Up",
                             "Clearance from the windward face to the inlet, in building heights. " +
                             "Guideline minimum 5; this is the clearance errors are most sensitive to.",
                             InputTier.Optional);
            inputs.AddNumber("Downstream", "Dn",
                             "Clearance from the leeward face to the outlet, in building heights. " +
                             "COST 732 asks for 15, AIJ for 10. Dominates the cell count.",
                             InputTier.Optional);
            inputs.AddNumber("Left", "L",
                             "Clearance to the left-hand side wall (looking downwind), in building heights. Guideline 5.",
                             InputTier.Optional);
            inputs.AddNumber("Right", "R",
                             "Clearance to the right-hand side wall (looking downwind), in building heights. Guideline 5.",
                             InputTier.Optional);
            inputs.AddNumber("Top", "T",
                             "Clearance from the tallest roof to the domain ceiling, in building heights. Guideline 5.",
                             InputTier.Optional);
            inputs.AddNumber("Below", "Bl",
                             "Depth below ground level, in building heights. Normally 0: the ground is the " +
                             "only physical boundary of the domain. Use it only to drop the floor to the " +
                             "lowest point of a terrain surface.",
                             InputTier.Optional, 0.0);

            inputs.AddBoolean("Absolute Clearances", "Abs",
                              "Read the six clearances as model units instead of building-height multiples.",
                              InputTier.Optional, false);
            inputs.AddNumber("Ground Level", "GL",
                             "Elevation of the domain floor, measured along the base plane normal. " +
                             "Defaults to the lowest point of the geometry.",
                             InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Domain", "D", "Sized CFD domain.", () => new Param_AeroDomain());
            outputs.AddBrep("Domain Brep", "B", "Domain boundary as a Brep.");

            outputs.AddNumber("Blockage Ratio", "Bkg",
                              "Frontal area of the geometry over the inlet area. Best practice is below 3%.",
                              InputTier.Optional);
            outputs.AddText("Warnings", "W", "Non-fatal advisories.",
                            InputTier.Optional, GH_ParamAccess.list);
            outputs.AddNumber("Building Height", "H",
                              "The height the clearances were multiplied by: tallest roof above ground level.",
                              InputTier.Optional);
            outputs.AddNumber("Size", "Sz",
                              "Domain length along the wind, width and height, in model units.",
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

            var windDir = GeometryHelpers.ReadOptionalNumber(this, da, "Wind Direction", 0.0);

            var basePlane = Plane.WorldXY;
            if (GetData(da, "Base Plane", ref basePlane) && !basePlane.IsValid)
            {
                ReportUnusableInput("Base Plane", "Base Plane is not a valid plane.");
                return;
            }

            var preset = ReadPreset(da, out var presetName);
            var absolute = false;
            GetData(da, "Absolute Clearances", ref absolute);

            var upstream = GeometryHelpers.ReadOptionalNumber(this, da, "Upstream", preset.Upstream);
            var downstream = GeometryHelpers.ReadOptionalNumber(this, da, "Downstream", preset.Downstream);
            var left = GeometryHelpers.ReadOptionalNumber(this, da, "Left", preset.Lateral);
            var right = GeometryHelpers.ReadOptionalNumber(this, da, "Right", preset.Lateral);
            var top = GeometryHelpers.ReadOptionalNumber(this, da, "Top", preset.Top);
            var below = GeometryHelpers.ReadOptionalNumber(this, da, "Below", 0.0);

            var frame = GeometryHelpers.WindFrame(basePlane, windDir);
            var local = GeometryHelpers.BoundsInFrame(geometry, frame);
            if (!local.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not compute geometry bounds.");
                return;
            }

            var groundLevel = GeometryHelpers.ReadOptionalNumber(this, da, "Ground Level", local.Min.Z);

            var buildingHeight = Math.Max(local.Max.Z - groundLevel, Rhino.RhinoMath.SqrtEpsilon);

            // In absolute mode the clearances are already model units; otherwise scale by H.
            var scale = absolute ? 1.0 : buildingHeight;

            var extentX = new Interval(local.Min.X - upstream * scale, local.Max.X + downstream * scale);
            var extentY = new Interval(local.Min.Y - left * scale, local.Max.Y + right * scale);
            var extentZ = new Interval(groundLevel - below * scale, local.Max.Z + top * scale);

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
            var blockage = frontalWidth * frontalHeight / Math.Max(domainWidth * domainHeight, Rhino.RhinoMath.ZeroTolerance);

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
                PaddingFactors = new[] { upstream, downstream, left, right, top, below },
            };

            GeometryHelpers.AppendBlockageWarning(blockage, domain.Warnings);
            GeometryHelpers.AppendDirectionalBlockageWarnings(
                frontalWidth / domainWidth, frontalHeight / domainHeight, domain.Warnings);
            GeometryHelpers.AppendOriginWarning(geomBounds, domain.Warnings);
            AppendClearanceWarnings(absolute, upstream, downstream, left, right, top, buildingHeight, domain.Warnings);

            if (!GeometryHelpers.BoundsContain(domain.Bounds, geomBounds))
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Domain does not enclose input geometry.");

            Message = $"{presetName}  H={buildingHeight:0.#}";

            SetData(da, "Domain", new GH_AeroDomain(domain));
            SetData(da, "Domain Brep", domainBrep);
            SetData(da, "Blockage Ratio", blockage);
            SetDataList(da, "Warnings", domain.Warnings);
            SetData(da, "Building Height", buildingHeight);
            SetDataList(da, "Size", new[] { extentX.Length, domainWidth, domainHeight });
        }

        private struct Preset
        {
            public double Upstream;
            public double Downstream;
            public double Lateral;
            public double Top;
        }

        private Preset ReadPreset(IGH_DataAccess da, out string name)
        {
            var raw = "Guideline";
            GetData(da, "Preset", ref raw);
            name = string.IsNullOrWhiteSpace(raw) ? "Guideline" : raw.Trim();

            if (name.StartsWith("c", StringComparison.OrdinalIgnoreCase))
            {
                name = "Compact";
                return new Preset
                {
                    Upstream = GuidelineUpstream,
                    Downstream = CompactDownstream,
                    Lateral = GuidelineLateral,
                    Top = GuidelineTop,
                };
            }

            if (!name.StartsWith("g", StringComparison.OrdinalIgnoreCase))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"Unknown preset '{name}'. Use Guideline or Compact.");
            }

            name = "Guideline";
            return new Preset
            {
                Upstream = GuidelineUpstream,
                Downstream = GuidelineDownstream,
                Lateral = GuidelineLateral,
                Top = GuidelineTop,
            };
        }

        /// <summary>
        /// Report clearances that fall short of the published minima. In absolute mode the
        /// supplied lengths are converted back to building heights first, so the advice is
        /// the same whichever way the numbers were entered.
        /// </summary>
        private static void AppendClearanceWarnings(bool absolute,
            double upstream, double downstream, double left, double right, double top,
            double buildingHeight, ICollection<string> warnings)
        {
            var h = Math.Max(buildingHeight, Rhino.RhinoMath.SqrtEpsilon);
            double InHeights(double v) => absolute ? v / h : v;

            void Check(string label, double value, double minimum, string source)
            {
                if (InHeights(value) < minimum - 1e-9)
                    warnings.Add($"{label} clearance is {InHeights(value):0.#}H, below the {source} minimum of {minimum:0.#}H.");
            }

            Check("Upstream", upstream, GuidelineUpstream, "COST 732");
            Check("Downstream", downstream, CompactDownstream, "AIJ");
            Check("Left", left, GuidelineLateral, "COST 732");
            Check("Right", right, GuidelineLateral, "COST 732");
            Check("Top", top, GuidelineTop, "COST 732");
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("WindBox");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindDomainBox);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
