using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Meshing
{
    public class MeshGradingComponent : AeroComponentBase
    {
        public MeshGradingComponent()
            : base("Mesh Grading", "MeshGrade",
                   "Define boundary-layer expansion ratios for near-wall grading.",
                   AeroCategories.Meshing) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Domain", "D", "CFD domain context for grading.",
                            () => new Param_AeroDomain(), InputTier.Primary);
            inputs.AddNumber("Expansion Ratios", "E", "Per-direction expansion ratios.",
                             InputTier.Optional, access: GH_ParamAccess.list);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddGenericParameter("Grading", "G", "Mesh grading specification.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("MeshGrade");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.MeshGrading);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
