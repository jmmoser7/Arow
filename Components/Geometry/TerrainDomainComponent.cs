using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Geometry
{
    public class TerrainDomainComponent : AeroComponentBase
    {
        public TerrainDomainComponent()
            : base("Terrain Domain", "Terrain",
                   "Build a terrain-following CFD domain with optional building cut-outs.",
                   AeroCategories.Geometry) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Terrain", "T", "Terrain surface (Mesh or Brep).", InputTier.Primary);
            inputs.AddGeometry("Buildings", "B", "Optional building geometry.", InputTier.Optional, GH_ParamAccess.list);
            inputs.AddNumber("Blend Width", "Bw", "Transition blend width around terrain edges.", InputTier.Optional, 5.0);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_AeroDomain(), "Domain", "D", "Terrain-following CFD domain.", GH_ParamAccess.item);
            pManager.AddMeshParameter("Ground Patch", "G", "Ground surface mesh patch.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Terrain");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.TerrainDomain);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
