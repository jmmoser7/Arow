using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class WindFactorsComponent : AeroComponentBase
    {
        public WindFactorsComponent()
            : base("Wind Factors", "WindFac",
                   "Compute wind amplification factors from field results.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Results", "R", "Field result to analyse.",
                            () => new Param_FieldResult(), InputTier.Primary);
            inputs.AddNumber("Reference Speed", "Uref", "Reference wind speed.", InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Amplification Factors", "AF", "Speed-up factors per sample.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("WindFac");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.WindFactors);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
