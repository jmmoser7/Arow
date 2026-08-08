using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Geometry
{
    public class WindDomainCylindricalComponent : AeroComponentBase
    {
        public WindDomainCylindricalComponent()
            : base("Wind Domain (Cylindrical)", "WindCyl",
                   "Build a cylindrical turntable domain centered on the geometry.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to enclose.",
                               InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Radius Factor", "Rf", "Radius as a multiple of the horizontal characteristic length.",
                             InputTier.Optional, 3.0);
            inputs.AddNumber("Height", "H", "Domain height above ground (model units). Optional override.",
                             InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_AeroDomain(), "Domain", "D", "Sized cylindrical CFD domain.", GH_ParamAccess.item);
            pManager.AddBrepParameter("Domain Brep", "B", "Domain boundary as a Brep.", GH_ParamAccess.item);
            pManager.AddCurveParameter("Turntable Axis", "A", "Vertical rotation axis for direction sweeps.", GH_ParamAccess.item);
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

            var radiusFactor = GeometryHelpers.ReadOptionalNumber(this, da, "Radius Factor", 3.0);

            var geomBounds = GeometryHelpers.CombinedBounds(geometry);
            if (!geomBounds.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not compute geometry bounds.");
                return;
            }

            var center = geomBounds.Center;
            center.Z = geomBounds.Min.Z;

            var spanX = geomBounds.Max.X - geomBounds.Min.X;
            var spanY = geomBounds.Max.Y - geomBounds.Min.Y;
            var charLength = Math.Max(spanX, spanY);
            if (charLength <= Rhino.RhinoMath.ZeroTolerance)
                charLength = Math.Max(geomBounds.Max.Z - geomBounds.Min.Z, 1.0);

            var radius = radiusFactor * charLength * 0.5;

            var defaultHeight = Math.Max(geomBounds.Max.Z - geomBounds.Min.Z, charLength) * 2.0;
            var height = InputHasData("Height")
                ? GeometryHelpers.ReadOptionalNumber(this, da, "Height", defaultHeight)
                : defaultHeight;

            var groundZ = geomBounds.Min.Z;
            var baseCircle = new Circle(new Plane(new Point3d(center.X, center.Y, groundZ), Vector3d.ZAxis), radius);
            var cylinder = new Cylinder(baseCircle, height);
            var domainBrep = cylinder.ToBrep(true, true);

            var axis = new Line(
                new Point3d(center.X, center.Y, groundZ),
                new Point3d(center.X, center.Y, groundZ + height));

            var domain = new AeroDomain
            {
                Kind = DomainKind.Cylindrical,
                Boundary = domainBrep,
                Bounds = domainBrep.GetBoundingBox(true),
                GeometryBounds = geomBounds,
                GroundPlane = new Plane(new Point3d(0, 0, groundZ), Vector3d.ZAxis),
                TurntableAxis = axis,
                BlockageRatio = 0.0,
                PaddingFactors = new[] { radiusFactor, radiusFactor, radiusFactor, height / Math.Max(geomBounds.Max.Z - groundZ, 1.0) },
            };

            domain.Warnings.Add("Cylindrical domain blockage ratio is not computed; use Domain Inspector with box domains for blockage checks.");

            da.SetData(0, new GH_AeroDomain(domain));
            da.SetData(1, domainBrep);
            da.SetData(2, axis.ToNurbsCurve());
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("WindCyl");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindDomainCylindrical);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
