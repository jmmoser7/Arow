using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Components.Meshing
{
    public class RefinementRegionComponent : AeroComponentBase
    {
        public RefinementRegionComponent()
            : base("Refinement Region", "RefRegion",
                   "Define a local mesh refinement zone for Auto Mesh.",
                   AeroCategories.Meshing) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Zone", "Z", "Volume or surface defining the refinement zone.",
                               InputTier.Primary);
            inputs.AddInteger("Level", "L", "Refinement level (higher = finer).",
                              InputTier.Optional, 1);
            inputs.AddText("Label", "N", "Optional label written to the mesh recipe.",
                           InputTier.Optional);
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddGenericParameter("Refinement", "R", "Refinement region object.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            IGH_GeometricGoo zoneGoo = null;
            if (!GetData(da, "Zone", ref zoneGoo) || zoneGoo == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Zone input is required.");
                return;
            }

            var zone = GH_Convert.ToGeometryBase(zoneGoo);
            if (zone == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Zone geometry is invalid.");
                return;
            }

            var level = MeshingHelpers.ReadOptionalInteger(this, da, "Level", 1);
            var label = MeshingHelpers.ReadOptionalText(this, da, "Label", null);

            var region = new RefinementRegion
            {
                Zone = zone,
                Level = level,
                Label = label,
            };

            da.SetData(0, new GH_ObjectWrapper(region));
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.RefinementRegion);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
