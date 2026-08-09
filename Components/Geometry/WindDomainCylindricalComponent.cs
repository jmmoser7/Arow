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
    /// Cylindrical turntable domain. The base plane sets up and the wind datum: air travels
    /// along the plane's -Y (same convention as the box domain), so rotating the plane rotates
    /// the cylinder, the turntable axis, and the analysis wind vector together.
    /// </summary>
    public class WindDomainCylindricalComponent : AeroComponentBase
    {
        public WindDomainCylindricalComponent()
            : base("Wind Domain (Cylindrical)", "WindCyl",
                   "Build a cylindrical turntable domain centered on the geometry. Wind flows from the upstream side of the base plane.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to enclose.",
                               InputTier.Primary, GH_ParamAccess.list);

            inputs.AddPlane("Base Plane", "Pl",
                            "Site plane the cylinder stands on. Its normal is the turntable axis; " +
                            "wind flows along its -Y (meteorological North = +Y on the plane). " +
                            "Rotating this plane rotates the domain Brep, the axis, and the wind " +
                            "vector together. Default is world XY.",
                            InputTier.Optional, Plane.WorldXY);

            inputs.AddNumber("Radius Factor", "Rf",
                             "Radius as a multiple of the horizontal characteristic length in the base plane.",
                             InputTier.Optional, 3.0);
            inputs.AddNumber("Height", "H",
                             "Domain height above ground along the base plane normal (model units). Optional override.",
                             InputTier.Optional);
            inputs.AddNumber("Ground Level", "GL",
                             "Elevation of the domain floor, measured along the base plane normal. " +
                             "Defaults to the lowest point of the geometry.",
                             InputTier.Optional);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddParam("Domain", "D", "Sized cylindrical CFD domain.", () => new Param_AeroDomain());
            outputs.AddBrep("Domain Brep", "B", "Domain boundary as a Brep.", InputTier.Optional);
            outputs.AddCurve("Turntable Axis", "A",
                             "Rotation axis (base-plane normal) for direction sweeps.",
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

            // Same wind datum as the box: direction 0 on the base plane, Frame.X = downwind.
            var frame = GeometryHelpers.WindFrame(basePlane, 0.0);
            var local = GeometryHelpers.BoundsInFrame(geometry, frame);
            if (!local.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not compute geometry bounds.");
                return;
            }

            var groundLevel = GeometryHelpers.ReadOptionalNumber(this, da, "Ground Level", local.Min.Z);
            var radiusFactor = GeometryHelpers.ReadOptionalNumber(this, da, "Radius Factor", 3.0);

            var spanX = local.Max.X - local.Min.X;
            var spanY = local.Max.Y - local.Min.Y;
            var charLength = Math.Max(spanX, spanY);
            if (charLength <= Rhino.RhinoMath.ZeroTolerance)
                charLength = Math.Max(local.Max.Z - groundLevel, 1.0);

            var radius = radiusFactor * charLength * 0.5;

            var defaultHeight = Math.Max(local.Max.Z - groundLevel, charLength) * 2.0;
            var height = InputHasData("Height")
                ? GeometryHelpers.ReadOptionalNumber(this, da, "Height", defaultHeight)
                : defaultHeight;

            if (radius <= Rhino.RhinoMath.ZeroTolerance || height <= Rhino.RhinoMath.ZeroTolerance)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    "Radius or height is degenerate. Check geometry bounds and Radius Factor.");
                return;
            }

            // Centre the cylinder on the geometry envelope in the wind frame; floor at ground.
            var center = frame.PointAt(
                0.5 * (local.Min.X + local.Max.X),
                0.5 * (local.Min.Y + local.Max.Y),
                groundLevel);

            var groundPlane = new Plane(center, frame.XAxis, frame.YAxis);
            var baseCircle = new Circle(groundPlane, radius);
            var cylinder = new Cylinder(baseCircle, height);
            var domainBrep = cylinder.ToBrep(true, true);
            if (domainBrep == null || !domainBrep.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Failed to build cylindrical domain Brep.");
                return;
            }

            var axis = new Line(center, center + frame.ZAxis * height);
            var geomBounds = GeometryHelpers.CombinedBounds(geometry);
            var buildingHeight = Math.Max(local.Max.Z - groundLevel, Rhino.RhinoMath.SqrtEpsilon);

            var domain = new AeroDomain
            {
                Kind = DomainKind.Cylindrical,
                Boundary = domainBrep,
                Bounds = domainBrep.GetBoundingBox(true),
                GeometryBounds = geomBounds,
                // Frame carries the analysis wind (X = downwind) even though a cylinder has
                // no LocalExtents for blockMesh; BoundaryResolver reads Frame.X as flow.
                Frame = frame,
                GroundPlane = groundPlane,
                TurntableAxis = axis,
                BlockageRatio = 0.0,
                BuildingHeight = buildingHeight,
                PaddingFactors = new[]
                {
                    radiusFactor,
                    radiusFactor,
                    radiusFactor,
                    height / Math.Max(buildingHeight, 1.0),
                },
            };

            domain.Warnings.Add(
                "Cylindrical domain blockage ratio is not computed; use Domain Inspector with box domains for blockage checks.");
            GeometryHelpers.AppendOriginWarning(geomBounds, domain.Warnings);

            Message = $"R={radius:0.#} →({frame.XAxis.X:0.##},{frame.XAxis.Y:0.##},{frame.XAxis.Z:0.##})";

            SetData(da, "Domain", new GH_AeroDomain(domain));
            SetData(da, "Domain Brep", domainBrep);
            SetData(da, "Turntable Axis", axis.ToNurbsCurve());
            SetDataList(da, "Warnings", domain.Warnings);
        }

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindDomainCylindrical);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
