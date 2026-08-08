using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Boundary
{
    public class OpeningVentComponent : AeroComponentBase
    {
        public OpeningVentComponent()
            : base("Opening / Vent", "Opening",
                   "Define an opening or ventilation boundary on surfaces.",
                   AeroCategories.Boundary) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Surfaces", "S", "Opening surfaces.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddText("Type", "T", "Opening type: inlet, outlet, or pressure.", InputTier.Optional, "inlet");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundary", "BC", "Opening boundary condition.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Surfaces"))
                return;

            var surfaces = new List<GeometryBase>();
            if (!BoundaryHelpers.TryCollectSurfaces(this, da, "Surfaces", surfaces))
            {
                ReportUnusableInput("Surfaces", "Surfaces contained no usable geometry.");
                return;
            }

            var openingType = BoundaryHelpers.ReadOptionalText(this, da, "Type", "inlet").Trim().ToLowerInvariant();
            if (openingType != "inlet" && openingType != "outlet" && openingType != "pressure")
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    $"Unknown opening type '{openingType}'. Use inlet, outlet, or pressure.");
                return;
            }

            var bc = new BoundaryCondition
            {
                Kind = BoundaryKind.Opening,
                OpeningType = openingType,
            };
            bc.Surfaces.AddRange(surfaces);

            da.SetData(0, new GH_BoundaryCondition(bc));
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Opening");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.OpeningVent);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
