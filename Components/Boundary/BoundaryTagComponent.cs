using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Boundary
{
    public class BoundaryTagComponent : AeroComponentBase
    {
        public BoundaryTagComponent()
            : base("Boundary Tag", "BTag",
                   "Tag surfaces with a boundary type (wall, inlet, outlet, slip, symmetry, ground).",
                   AeroCategories.Boundary) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Surfaces", "S", "Surfaces to assign.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddText("Type", "T", "Boundary type: wall, inlet, outlet, slip, symmetry, or ground.",
                           InputTier.Primary, "wall");
            inputs.AddText("Name", "N", "Optional patch name.", InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundary", "BC", "Tagged boundary condition.", GH_ParamAccess.item);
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

            string typeText = "wall";
            if (!GetData(da, "Type", ref typeText) || string.IsNullOrWhiteSpace(typeText))
                typeText = "wall";

            if (!BoundaryHelpers.TryParseBoundaryKind(typeText, out var kind))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    $"Unknown boundary type '{typeText}'. Use wall, inlet, outlet, slip, symmetry, or ground.");
                return;
            }

            var bc = new BoundaryCondition { Kind = kind };
            bc.Surfaces.AddRange(surfaces);

            var name = BoundaryHelpers.ReadOptionalText(this, da, "Name", null);
            if (!string.IsNullOrWhiteSpace(name))
                bc.Name = name;

            da.SetData(0, new GH_BoundaryCondition(bc));
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("BTag");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.BoundaryTag);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
