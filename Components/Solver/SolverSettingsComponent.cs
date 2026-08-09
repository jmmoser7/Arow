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
                   "Configure the engine, the question being asked, and the fluid it is asked about.",
                   AeroCategories.Solver) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            // Which engine and which question are the two answers nobody can default;
            // everything below is a defensible default the user reveals with the "+" when
            // they need it. Declaration order is the disclosure order.
            inputs.AddText("Engine", "E", "CFD engine: OpenFOAM, OpenLB, FluidX3D, or FFD.",
                           InputTier.Primary, "OpenFOAM");
            inputs.AddText("Turbulence Model", "Turb", "Turbulence closure (e.g. kOmegaSST).",
                           InputTier.Optional, "kOmegaSST");
            inputs.AddText("Scheme Preset", "Sch", "Numerical scheme preset: robust, balanced, or accurate.",
                           InputTier.Optional, "balanced");
            inputs.AddText("Study Type", "Study", "Study category: wind, transient, buoyancy, or ventilation.",
                           InputTier.Primary, "wind");

            // The fluid used to be a constant buried in the OpenFOAM writer. A lattice engine
            // derives its whole unit system from it, so it has to be stated once here and
            // carried to whichever backend is wired up.
            inputs.AddNumber("Kinematic Viscosity", "Nu",
                             "Kinematic viscosity in m2/s. Air at 20 C is 1.5e-5. This sets the " +
                             "Reynolds number, and on a lattice engine it also sets the relaxation time.",
                             InputTier.Optional, 1.5e-5);
            inputs.AddNumber("Air Density", "Rho",
                             "Density in kg/m3. Air at sea level is 1.225. Used to convert the " +
                             "solved pressure field into pascals.",
                             InputTier.Optional, 1.225);

            inputs.AddParam("Advanced Settings", "Adv", "Advanced numerics overrides.",
                            () => new Param_AeroSettings(), InputTier.Optional);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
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

            var viscosity = SolverHelpers.ReadOptionalNumber(this, da, "Kinematic Viscosity", 1.5e-5);
            var density = SolverHelpers.ReadOptionalNumber(this, da, "Air Density", 1.225);

            if (viscosity <= 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Kinematic viscosity must be positive. Falling back to air at 1.5e-5 m2/s.");
                viscosity = 1.5e-5;
            }

            if (density <= 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    "Density must be positive. Falling back to air at 1.225 kg/m3.");
                density = 1.225;
            }

            var solver = new SolverConfig
            {
                Engine = SolverHelpers.ParseEngine(engineText),
                Turbulence = SolverHelpers.ParseTurbulenceModel(turbulenceText),
                SchemePreset = SolverHelpers.NormalizeSchemePreset(schemeText),
                Study = SolverHelpers.ParseStudyType(studyText),
                KinematicViscosity = viscosity,
                Density = density,
            };

            GH_AeroSettings advGoo = null;
            if (GetData(da, "Advanced Settings", ref advGoo) && advGoo?.Value != null)
                solver.Advanced = advGoo.Value.Duplicate();

            da.SetData(0, new GH_SolverConfig(solver));
        }

        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.SolverSettings);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
