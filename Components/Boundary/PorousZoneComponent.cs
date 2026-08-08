using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Boundary
{
    public class PorousZoneComponent : AeroComponentBase
    {
        public PorousZoneComponent()
            : base("Porous Zone", "Porous",
                   "Define a porous resistance zone (vegetation, louvers, etc.).",
                   AeroCategories.Boundary) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Geometry", "G", "Volume geometry for the porous zone.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Leaf Area Density", "LAD", "Leaf area density.", InputTier.Optional);
            inputs.AddNumber("Resistance", "R", "Porous resistance coefficient.", InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundary", "BC", "Porous zone boundary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Geometry"))
                return;

            var geometry = new List<GeometryBase>();
            if (!BoundaryHelpers.TryCollectSurfaces(this, da, "Geometry", geometry))
            {
                ReportUnusableInput("Geometry", "Geometry contained no usable zone volumes.");
                return;
            }

            var bc = new BoundaryCondition
            {
                Kind = BoundaryKind.Porous,
                LeafAreaDensity = BoundaryHelpers.ReadOptionalNumber(this, da, "Leaf Area Density", 0.0),
                PorousResistance = BoundaryHelpers.ReadOptionalNumber(this, da, "Resistance", 0.0),
            };
            bc.Surfaces.AddRange(geometry);

            da.SetData(0, new GH_BoundaryCondition(bc));
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Porous");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.PorousZone);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
