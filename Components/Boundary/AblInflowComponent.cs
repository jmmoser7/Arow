using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Boundary
{
    public class AblInflowComponent : AeroComponentBase
    {
        public AblInflowComponent()
            : base("ABL Inflow", "ABL",
                   "Atmospheric boundary layer inflow profile (speed, height, roughness).",
                   AeroCategories.Boundary) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddNumber("Reference Speed", "U", "Reference wind speed at reference height.", InputTier.Primary);
            inputs.AddNumber("Reference Height", "Zref", "Height of the reference speed.", InputTier.Optional, 10.0);
            inputs.AddNumber("Roughness z0", "z0", "Surface roughness length.", InputTier.Optional, 0.03);
            inputs.AddNumber("Wind Direction", "Dir",
                             "Meteorological wind direction in degrees (0 = from North). " +
                             "Ignored when the wind domain carries a Base Plane frame — " +
                             "the domain's upstream face then defines the analysis wind.",
                             InputTier.Optional, 0.0);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundary", "BC", "ABL inflow boundary.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("Reference Speed"))
                return;

            double speed = 0;
            if (!GetData(da, "Reference Speed", ref speed))
            {
                ReportUnusableInput("Reference Speed", "Reference Speed could not be read as a number.");
                return;
            }

            var bc = new BoundaryCondition
            {
                Kind = BoundaryKind.AblInflow,
                ReferenceSpeed = speed,
                ReferenceHeight = BoundaryHelpers.ReadOptionalNumber(this, da, "Reference Height", 10.0),
                RoughnessZ0 = BoundaryHelpers.ReadOptionalNumber(this, da, "Roughness z0", 0.03),
                DirectionDegrees = BoundaryHelpers.ReadOptionalNumber(this, da, "Wind Direction", 0.0),
            };

            da.SetData(0, new GH_BoundaryCondition(bc));
        }

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.AblInflow);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
