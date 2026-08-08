using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Goo;

namespace AeroGH.Components.Visualization
{
    public class PathlineParticleTraceComponent : AeroComponentBase
    {
        public PathlineParticleTraceComponent()
            : base("Pathline / Particle Trace", "Pathline",
                   "Trace particle paths through a transient vector field.",
                   AeroCategories.Visualization) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Field", "F", "Vector field result.",
                            () => new Param_FieldResult(), InputTier.Primary);
            inputs.AddPoint("Seeds", "S", "Particle seed points.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Time", "T", "Time to trace from.", InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddCurveParameter("Particle Paths", "P", "Integrated particle path curves.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da) => ReportStub();

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Pathline");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.PathlineParticleTrace);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
