using Grasshopper.Kernel;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Solver
{
    public class SolverSettingsComponent : AeroComponentBase
    {
        public SolverSettingsComponent()
            : base("Solver Settings", "SolverSet",
                   "Configure engine, turbulence, and numerical scheme presets.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddText("Engine", "E", "CFD engine: OpenFOAM, OpenLB, FluidX3D, or FFD.",
                           InputTier.Primary, "OpenFOAM");
            inputs.AddText("Turbulence Model", "Turb", "Turbulence closure (e.g. kOmegaSST).",
                           InputTier.Optional, "kOmegaSST");
            inputs.AddText("Scheme Preset", "Sch", "Numerical scheme preset: robust, balanced, or accurate.",
                           InputTier.Optional, "balanced");
            inputs.AddText("Study Type", "Study", "Study category: wind, transient, buoyancy, or ventilation.",
                           InputTier.Optional, "wind");
            inputs.AddParam("Advanced Settings", "Adv", "Advanced numerics overrides.",
                            () => new Param_AeroSettings(), InputTier.Optional);
        }

        protected override void RegisterStandardOutputs(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new Param_SolverConfig(), "Solver", "Solver",
                                  "Solver configuration for simulation components.", GH_ParamAccess.item);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var engineText = SolverHelpers.ReadOptionalText(this, da, "Engine", "OpenFOAM");
            var turbulenceText = SolverHelpers.ReadOptionalText(this, da, "Turbulence Model", "kOmegaSST");
            var schemeText = SolverHelpers.ReadOptionalText(this, da, "Scheme Preset", "balanced");
            var studyText = SolverHelpers.ReadOptionalText(this, da, "Study Type", "wind");

            var solver = new SolverConfig
            {
                Engine = SolverHelpers.ParseEngine(engineText),
                Turbulence = SolverHelpers.ParseTurbulenceModel(turbulenceText),
                SchemePreset = SolverHelpers.NormalizeSchemePreset(schemeText),
                Study = SolverHelpers.ParseStudyType(studyText),
            };

            GH_AeroSettings advGoo = null;
            if (GetData(da, "Advanced Settings", ref advGoo) && advGoo?.Value != null)
                solver.Advanced = advGoo.Value.Duplicate();

            da.SetData(0, new GH_SolverConfig(solver));
        }

        protected override System.Drawing.Bitmap Icon => null;
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.SolverSettings);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
