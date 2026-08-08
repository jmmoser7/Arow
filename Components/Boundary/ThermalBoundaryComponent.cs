using System.Collections.Generic;
using Grasshopper.Kernel;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Boundary
{
    public class ThermalBoundaryComponent : AeroComponentBase
    {
        public ThermalBoundaryComponent()
            : base("Thermal Boundary", "Thermal",
                   "Assign thermal boundary conditions to surfaces.",
                   AeroCategories.Boundary) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddGeometry("Surfaces", "S", "Surfaces to assign.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddNumber("Temperature", "T", "Fixed temperature in Kelvin.", InputTier.Optional, 293.15);
            inputs.AddNumber("Heat Flux", "Q", "Heat flux in W/m².", InputTier.Optional);
            inputs.AddText("Mode", "M", "Thermal mode: fixedT, heatFlux, or adiabatic.", InputTier.Optional, "fixedT");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_BoundaryCondition(), "Boundary", "BC", "Thermal boundary condition.", GH_ParamAccess.item);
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

            var modeText = BoundaryHelpers.ReadOptionalText(this, da, "Mode", "fixedT");
            if (!BoundaryHelpers.TryParseThermalMode(modeText, out var mode))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                    $"Unknown thermal mode '{modeText}'. Use fixedT, heatFlux, or adiabatic.");
                return;
            }

            var bc = new BoundaryCondition
            {
                Kind = BoundaryKind.Thermal,
                ThermalMode = mode,
                Temperature = BoundaryHelpers.ReadOptionalNumber(this, da, "Temperature", 293.15),
                HeatFlux = BoundaryHelpers.ReadOptionalNumber(this, da, "Heat Flux", 0.0),
            };
            bc.Surfaces.AddRange(surfaces);

            da.SetData(0, new GH_BoundaryCondition(bc));
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("Thermal");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.ThermalBoundary);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
