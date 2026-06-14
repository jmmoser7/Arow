using System;
using AeroGH.Core;
using AeroGH.Core.Model;
using Grasshopper.Kernel;

namespace AeroGH.Components.Solver
{
    internal static class SolverHelpers
    {
        public static double ReadOptionalNumber(AeroComponentBase component, IGH_DataAccess da,
            string name, double fallback)
        {
            double value = fallback;
            if (component.InputHasData(name))
                component.GetData(da, name, ref value);
            return value;
        }

        public static int ReadOptionalInteger(AeroComponentBase component, IGH_DataAccess da,
            string name, int fallback)
        {
            int value = fallback;
            if (component.InputHasData(name))
                component.GetData(da, name, ref value);
            return value;
        }

        public static string ReadOptionalText(AeroComponentBase component, IGH_DataAccess da,
            string name, string fallback)
        {
            string value = fallback;
            if (component.InputHasData(name))
                component.GetData(da, name, ref value);
            return value ?? fallback;
        }

        public static SolverEngine ParseEngine(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return SolverEngine.OpenFoam;

            var trimmed = text.Trim();
            if (Enum.TryParse(trimmed, true, out SolverEngine parsed))
                return parsed;

            if (trimmed.Equals("OpenFOAM", StringComparison.OrdinalIgnoreCase))
                return SolverEngine.OpenFoam;
            if (trimmed.Equals("OpenLB", StringComparison.OrdinalIgnoreCase))
                return SolverEngine.OpenLb;
            if (trimmed.Equals("FluidX3D", StringComparison.OrdinalIgnoreCase))
                return SolverEngine.FluidX3D;
            if (trimmed.Equals("FFD", StringComparison.OrdinalIgnoreCase))
                return SolverEngine.Ffd;

            return SolverEngine.OpenFoam;
        }

        public static TurbulenceModel ParseTurbulenceModel(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return TurbulenceModel.KOmegaSst;

            var trimmed = text.Trim();
            if (Enum.TryParse(trimmed, true, out TurbulenceModel parsed))
                return parsed;

            switch (trimmed.ToLowerInvariant())
            {
                case "komegasst":
                case "k-omega-sst":
                case "k_omega_sst":
                    return TurbulenceModel.KOmegaSst;
                case "kepsilon":
                case "k-epsilon":
                case "k_epsilon":
                    return TurbulenceModel.KEpsilon;
                case "laminar":
                    return TurbulenceModel.Laminar;
                case "realizablekepsilon":
                case "realizable-k-epsilon":
                    return TurbulenceModel.RealizableKEpsilon;
                case "lessmagorinsky":
                case "les-smagorinsky":
                    return TurbulenceModel.LesSmagorinsky;
                default:
                    return TurbulenceModel.KOmegaSst;
            }
        }

        public static StudyType ParseStudyType(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return StudyType.SteadyWind;

            var trimmed = text.Trim();
            if (Enum.TryParse(trimmed, true, out StudyType parsed))
                return parsed;

            switch (trimmed.ToLowerInvariant())
            {
                case "wind":
                case "steadywind":
                case "steady":
                    return StudyType.SteadyWind;
                case "transient":
                case "transientwind":
                    return StudyType.TransientWind;
                case "buoyancy":
                    return StudyType.Buoyancy;
                case "ventilation":
                case "naturalventilation":
                    return StudyType.NaturalVentilation;
                default:
                    return StudyType.SteadyWind;
            }
        }

        public static string NormalizeSchemePreset(string preset)
        {
            if (string.IsNullOrWhiteSpace(preset))
                return "balanced";

            var p = preset.Trim().ToLowerInvariant();
            if (p == "robust" || p == "balanced" || p == "accurate")
                return p;

            return "balanced";
        }
    }
}
