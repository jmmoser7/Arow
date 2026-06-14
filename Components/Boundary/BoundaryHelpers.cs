using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Components.Boundary
{
    internal static class BoundaryHelpers
    {
        public static bool TryCollectSurfaces(AeroComponentBase component, IGH_DataAccess da,
            string inputName, List<GeometryBase> surfaces)
        {
            surfaces.Clear();
            var goos = new List<IGH_Goo>();
            if (!component.GetDataList(da, inputName, goos) || goos.Count == 0)
                return false;

            foreach (var goo in goos)
            {
                if (goo == null) continue;
                var geom = GH_Convert.ToGeometryBase(goo);
                if (geom != null)
                    surfaces.Add(geom);
            }

            return surfaces.Count > 0;
        }

        public static double ReadOptionalNumber(AeroComponentBase component, IGH_DataAccess da,
            string name, double fallback)
        {
            double value = fallback;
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

        public static bool TryParseBoundaryKind(string typeText, out BoundaryKind kind)
        {
            kind = BoundaryKind.Wall;
            if (string.IsNullOrWhiteSpace(typeText))
                return false;

            switch (typeText.Trim().ToLowerInvariant())
            {
                case "wall": kind = BoundaryKind.Wall; return true;
                case "inlet": kind = BoundaryKind.UniformInflow; return true;
                case "outlet": kind = BoundaryKind.Outlet; return true;
                case "slip": kind = BoundaryKind.Slip; return true;
                case "symmetry": kind = BoundaryKind.Symmetry; return true;
                case "ground": kind = BoundaryKind.Ground; return true;
                default: return false;
            }
        }

        public static bool TryParseThermalMode(string modeText, out ThermalBoundaryMode mode)
        {
            mode = ThermalBoundaryMode.FixedTemperature;
            if (string.IsNullOrWhiteSpace(modeText))
                return true;

            switch (modeText.Trim().ToLowerInvariant())
            {
                case "fixedt":
                case "fixedtemperature":
                case "fixed_t":
                    mode = ThermalBoundaryMode.FixedTemperature;
                    return true;
                case "heatflux":
                case "heat_flux":
                    mode = ThermalBoundaryMode.HeatFlux;
                    return true;
                case "adiabatic":
                    mode = ThermalBoundaryMode.Adiabatic;
                    return true;
                default:
                    return false;
            }
        }
    }
}
