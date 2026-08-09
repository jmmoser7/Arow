using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Geometry
{
    public class DomainInspectorComponent : AeroComponentBase
    {
        public DomainInspectorComponent()
            : base("Domain Inspector", "DomInspect",
                   "Validate domain sizing, clearances, and blockage before meshing.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Domain", "D", "CFD domain to inspect.",
                            () => new Param_AeroDomain(), InputTier.Primary);
            inputs.AddGeometry("Geometry", "G", "Optional geometry to re-check blockage.",
                               InputTier.Optional, GH_ParamAccess.list);
        }

        protected override void RegisterAeroOutputs(AeroOutputs outputs)
        {
            outputs.AddText("Warnings", "W", "Advisories.", InputTier.Primary, GH_ParamAccess.list);
            outputs.AddNumber("Blockage Ratio", "Bkg", "Frontal blockage ratio.", InputTier.Optional);
            outputs.AddNumber("Clearances", "Clr",
                              "Upstream, downstream, lateral and top clearances, in model units.",
                              InputTier.Optional, GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Domain"))
                return;

            GH_AeroDomain domGoo = null;
            if (!GetData(da, "Domain", ref domGoo) || domGoo?.Value == null)
            {
                ReportUnusableInput("Domain", "Domain could not be read. Connect a Wind Domain component.");
                return;
            }

            var domain = domGoo.Value;
            var warnings = new List<string>(domain.Warnings);
            var geomBounds = domain.GeometryBounds;

            var geometry = new List<GeometryBase>();
            if (GeometryHelpers.TryCollectGeometry(da, this, "Geometry", geometry))
                geomBounds = GeometryHelpers.CombinedBounds(geometry);

            var buildingHeight = domain.BuildingHeight > 0
                ? domain.BuildingHeight
                : geomBounds.IsValid
                    ? Math.Max(geomBounds.Max.Z - domain.GroundPlane.Origin.Z, Rhino.RhinoMath.SqrtEpsilon)
                    : Math.Max(domain.Bounds.Max.Z - domain.Bounds.Min.Z, Rhino.RhinoMath.SqrtEpsilon);

            var clearances = ComputeClearances(domain, geomBounds, buildingHeight);

            var blockage = domain.BlockageRatio;
            if (geomBounds.IsValid && domain.Boundary != null)
            {
                var flow = InferFlowDirection(domain);
                var lateral = Vector3d.CrossProduct(Vector3d.ZAxis, flow);
                if (!lateral.Unitize()) lateral = Vector3d.XAxis;

                GeometryHelpers.ProjectExtents(domain.Bounds, flow, lateral, domain.GroundPlane.Origin.Z,
                    out var dMinFlow, out var dMaxFlow, out var dMinLat, out var dMaxLat,
                    out var dMinZ, out var dMaxZ);

                var inletArea = (dMaxLat - dMinLat) * (dMaxZ - dMinZ);
                blockage = GeometryHelpers.ComputeBlockageRatio(geomBounds, domain.GroundPlane.Origin.Z, flow, inletArea);
            }

            GeometryHelpers.AppendBlockageWarning(blockage, warnings);
            if (geomBounds.IsValid)
            {
                GeometryHelpers.AppendOriginWarning(geomBounds, warnings);
                GeometryHelpers.AppendEnclosureWarning(domain.Bounds, geomBounds, warnings);
                if (!GeometryHelpers.BoundsContain(domain.Bounds, geomBounds))
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                        "Domain does not enclose input geometry.");
            }

            ValidateClearances(clearances, buildingHeight, domain.PaddingFactors, warnings);

            AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                "Domain Inspector: check clearances and blockage before meshing.");

            SetData(da, "Blockage Ratio", blockage);
            SetDataList(da, "Clearances", clearances);
            SetDataList(da, "Warnings", warnings);
        }

        private static List<double> ComputeClearances(AeroDomain domain, BoundingBox geomBounds, double buildingHeight)
        {
            // Always measure clearances from geometry vs domain bounds when possible.
            // PaddingFactors are recommendations for ValidateClearances â€” returning them
            // here made the validation tautological (applied == recommended) and ignored
            // wind-aligned extents.
            if (!geomBounds.IsValid || !domain.Bounds.IsValid)
            {
                // PaddingFactors are world-unit clearances applied when the domain was built.
                if (domain.PaddingFactors != null && domain.PaddingFactors.Length >= 4)
                {
                    return new List<double>
                    {
                        domain.PaddingFactors[0],
                        domain.PaddingFactors[1],
                        domain.PaddingFactors[2],
                        domain.PaddingFactors[3],
                    };
                }
                return new List<double> { 0, 0, 0, 0 };
            }

            var groundZ = domain.GroundPlane.Origin.Z;
            var flow = InferFlowDirection(domain);
            var lateral = Vector3d.CrossProduct(Vector3d.ZAxis, flow);
            if (!lateral.Unitize()) lateral = Vector3d.XAxis;

            GeometryHelpers.ProjectExtents(domain.Bounds, flow, lateral, groundZ,
                out var dMinFlow, out var dMaxFlow, out var dMinLat, out var dMaxLat,
                out var dMinZ, out var dMaxZ);
            GeometryHelpers.ProjectExtents(geomBounds, flow, lateral, groundZ,
                out var gMinFlow, out var gMaxFlow, out var gMinLat, out var gMaxLat,
                out var gMinZ, out var gMaxZ);

            return new List<double>
            {
                Math.Max(0, gMinFlow - dMinFlow), // upstream (against flow)
                Math.Max(0, dMaxFlow - gMaxFlow), // downstream
                Math.Max(0, Math.Min(gMinLat - dMinLat, dMaxLat - gMaxLat)), // lateral (tightest side)
                Math.Max(0, dMaxZ - gMaxZ), // top
            };
        }

        private static Vector3d InferFlowDirection(AeroDomain domain)
        {
            // Box and cylinder domains both store a wind frame whose X axis is downwind.
            // Guessing from the longest brep edge is only a fallback for domains that
            // predate the frame (IsOriented also requires LocalExtents; Frame alone is enough).
            if (domain.Frame.HasValue)
                return domain.Frame.Value.XAxis;

            if (domain.Boundary != null)
            {
                var edges = domain.Boundary.Edges;
                var maxLen = 0.0;
                var dir = Vector3d.YAxis;
                foreach (var edge in edges)
                {
                    if (edge == null) continue;
                    var crv = edge.EdgeCurve;
                    if (crv == null) continue;
                    var len = crv.GetLength();
                    if (len > maxLen)
                    {
                        var p0 = crv.PointAtStart;
                        var p1 = crv.PointAtEnd;
                        var v = p1 - p0;
                        v.Z = 0;
                        if (v.Unitize())
                        {
                            maxLen = len;
                            dir = v;
                        }
                    }
                }
                return dir;
            }

            return Vector3d.YAxis;
        }

        private static void ValidateClearances(IReadOnlyList<double> clearances, double buildingHeight,
            double[] paddingFactors, ICollection<string> warnings)
        {
            if (clearances == null || clearances.Count < 4 || buildingHeight <= 0) return;

            var names = new[] { "upstream", "downstream", "lateral", "top" };

            // PaddingFactors from Wind Domain Box are world-unit clearances actually applied.
            // Without them, fall back to COST 732 / AIJ multiples of building height.
            double[] recommended;
            if (paddingFactors != null && paddingFactors.Length >= 6)
            {
                recommended = new[]
                {
                    paddingFactors[0],
                    paddingFactors[1],
                    Math.Min(paddingFactors[2], paddingFactors[3]),
                    paddingFactors[4],
                };
            }
            else if (paddingFactors != null && paddingFactors.Length >= 4)
            {
                recommended = paddingFactors;
            }
            else
            {
                recommended = new[]
                {
                    5.0 * buildingHeight,
                    15.0 * buildingHeight,
                    5.0 * buildingHeight,
                    5.0 * buildingHeight,
                };
            }

            for (var i = 0; i < 4; i++)
            {
                var minRecommended = recommended[i] * 0.9;
                if (clearances[i] < minRecommended)
                    warnings.Add(
                        $"Clearance {names[i]} ({clearances[i]:F1}) is below recommended (~{recommended[i]:F1} model units).");
            }
        }

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.DomainInspector);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
