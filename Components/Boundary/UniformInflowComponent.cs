using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Boundary
{
    public class UniformInflowComponent : AeroComponentBase
    {
        public UniformInflowComponent()
            : base("Uniform Inflow", "UniIn",
                   "Uniform-speed inflow boundary.",
                   AeroCategories.Boundary) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddNumber("Speed", "U", "Inflow speed magnitude.", InputTier.Primary);
            inputs.AddNumber("Direction", "Dir",
                             "Meteorological wind direction in degrees (0 = from North). " +
                             "Ignored when the wind domain carries a Base Plane frame — " +
                             "the domain's upstream face then defines the analysis wind.",
                             InputTier.Optional, 0.0);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundary", "BC", "Uniform inflow boundary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Speed"))
                return;

            double speed = 0;
            if (!GetData(da, "Speed", ref speed))
            {
                ReportUnusableInput("Speed", "Speed could not be read as a number.");
                return;
            }

            var bc = new BoundaryCondition
            {
                Kind = BoundaryKind.UniformInflow,
                ReferenceSpeed = speed,
                DirectionDegrees = BoundaryHelpers.ReadOptionalNumber(this, da, "Direction", 0.0),
            };

            da.SetData(0, new GH_BoundaryCondition(bc));
        }

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.UniformInflow);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
