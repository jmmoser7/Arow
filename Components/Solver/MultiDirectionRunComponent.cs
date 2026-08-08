using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class MultiDirectionRunComponent : AeroComponentBase
    {
        public MultiDirectionRunComponent()
            : base("Multi-Direction Run", "MultiDir",
                   "Run multiple wind directions from a solved case.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Base case handle.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddNumber("Directions", "Dirs", "Wind directions to simulate (degrees).",
                             InputTier.Primary, null, GH_ParamAccess.list);
            inputs.AddGeneric("Wind Rose", "Rose", "Optional wind rose weighting data.",
                              InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_CaseHandle(), "Results", "Results",
                                  "Case handles per direction.", GH_ParamAccess.list);
            pManager.AddTextParameter("Status", "S", "Run status.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("MultiDir");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.MultiDirectionRun);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
