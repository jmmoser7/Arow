using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Visualization
{
    public class IsosurfaceComponent : AeroComponentBase
    {
        public IsosurfaceComponent()
            : base("Isosurface", "Iso",
                   "Extract an isosurface from a scalar field at a given value.",
                   AeroCategories.Visualization) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Field", "F", "Scalar field result.",
                            () => new Param_FieldResult(), InputTier.Primary);
            inputs.AddNumber("Value", "V", "Isosurface threshold value.", InputTier.Primary);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddMeshParameter("Isosurface", "M", "Isosurface mesh.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Iso");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.Isosurface);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
