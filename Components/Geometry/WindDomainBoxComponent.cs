using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Geometry
{
    public class WindDomainBoxComponent : AeroComponentBase
    {
        public WindDomainBoxComponent()
            : base("Wind Domain (Box)", "WindBox",
                   "Build a wind-tunnel box domain sized from building geometry and padding factors.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Geometry", "G", "Buildings or site geometry to enclose.",
                               InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Wind Direction", "Dir", "Meteorological wind direction in degrees (0 = from North).",
                             InputTier.Optional, 0.0);
            inputs.AddNumber("Upstream", "Up", "Upstream padding in building-height multiples.", InputTier.Optional, 3.0);
            inputs.AddNumber("Downstream", "Dn", "Downstream padding in building-height multiples.", InputTier.Optional, 15.0);
            inputs.AddNumber("Lateral", "Lat", "Lateral padding in building-height multiples.", InputTier.Optional, 5.0);
            inputs.AddNumber("Top", "Top", "Top padding in building-height multiples.", InputTier.Optional, 5.0);
            inputs.AddNumber("Ground Level", "GL", "Ground reference elevation.", InputTier.Optional);
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_AeroDomain(), "Domain", "D", "Sized CFD domain.", GH_ParamAccess.item);
            pManager.AddBrepParameter("Domain Brep", "B", "Domain boundary as a Brep.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Blockage Ratio", "Bkg", "Frontal blockage ratio.", GH_ParamAccess.item);
            pManager.AddTextParameter("Warnings", "W", "Non-fatal advisories.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var geometry = new List<GeometryBase>();
            if (!GeometryHelpers.TryCollectGeometry(da, this, "Geometry", geometry))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Geometry input is empty or invalid.");
                return;
            }

            var windDir = GeometryHelpers.ReadOptionalNumber(this, da, "Wind Direction", 0.0);
            var upstream = GeometryHelpers.ReadOptionalNumber(this, da, "Upstream", 3.0);
            var downstream = GeometryHelpers.ReadOptionalNumber(this, da, "Downstream", 15.0);
            var lateral = GeometryHelpers.ReadOptionalNumber(this, da, "Lateral", 5.0);
            var top = GeometryHelpers.ReadOptionalNumber(this, da, "Top", 5.0);

            var geomBounds = GeometryHelpers.CombinedBounds(geometry);
            if (!geomBounds.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Could not compute geometry bounds.");
                return;
            }

            var groundZ = InputHasData("Ground Level")
                ? GeometryHelpers.ReadOptionalNumber(this, da, "Ground Level", geomBounds.Min.Z)
                : geomBounds.Min.Z;

            var buildingHeight = Math.Max(geomBounds.Max.Z - groundZ, Rhino.RhinoMath.SqrtEpsilon);

            var flow = GeometryHelpers.FlowDirection(windDir);
            var lateralAxis = Vector3d.CrossProduct(Vector3d.ZAxis, flow);
            if (!lateralAxis.Unitize())
                lateralAxis = Vector3d.XAxis;

            GeometryHelpers.ProjectExtents(geomBounds, flow, lateralAxis, groundZ,
                out var minFlow, out var maxFlow, out var minLat, out var maxLat,
                out _, out var maxZ);

            var domainMinFlow = minFlow - upstream * buildingHeight;
            var domainMaxFlow = maxFlow + downstream * buildingHeight;
            var domainMinLat = minLat - lateral * buildingHeight;
            var domainMaxLat = maxLat + lateral * buildingHeight;
            var domainMinZ = groundZ;
            var domainMaxZ = maxZ + top * buildingHeight;

            var origin = Point3d.Origin;
            var domainBrep = GeometryHelpers.BuildOrientedBox(origin, flow, lateralAxis,
                domainMinFlow, domainMaxFlow, domainMinLat, domainMaxLat, domainMinZ, domainMaxZ);

            var domainWidth = domainMaxLat - domainMinLat;
            var domainHeight = domainMaxZ - domainMinZ;
            var inletArea = domainWidth * domainHeight;

            var blockage = GeometryHelpers.ComputeBlockageRatio(geomBounds, groundZ, flow, inletArea);

            var domain = new AeroDomain
            {
                Kind = DomainKind.Box,
                Boundary = domainBrep,
                Bounds = domainBrep.GetBoundingBox(true),
                GeometryBounds = geomBounds,
                GroundPlane = new Plane(new Point3d(0, 0, groundZ), Vector3d.ZAxis),
                BlockageRatio = blockage,
                PaddingFactors = new[] { upstream, downstream, lateral, top },
            };

            GeometryHelpers.AppendBlockageWarning(blockage, domain.Warnings);
            GeometryHelpers.AppendOriginWarning(geomBounds, domain.Warnings);

            da.SetData(0, new GH_AeroDomain(domain));
            da.SetData(1, domainBrep);
            da.SetData(2, blockage);
            da.SetDataList(3, domain.Warnings);
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindDomainBox);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
