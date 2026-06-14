using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using AeroGH.Core;
using AeroGH.Core.Model;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;

namespace AeroGH.Components.Meshing
{
    internal static class MeshingHelpers
    {
        private static readonly Regex IllegalCellsPattern =
            new Regex(@"(\d+)\s+illegal", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FailedChecksPattern =
            new Regex(@"Failed\s+(\d+)\s+mesh\s+checks", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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

        public static string NormalizeQualityPreset(string preset)
        {
            if (string.IsNullOrWhiteSpace(preset))
                return "balanced";

            var p = preset.Trim().ToLowerInvariant();
            if (p == "draft" || p == "balanced" || p == "fine")
                return p;

            return "balanced";
        }

        public static bool TryCollectGeometry(IGH_DataAccess da, AeroComponentBase component,
            string inputName, List<GeometryBase> geometry)
        {
            geometry.Clear();
            var goos = new List<IGH_Goo>();
            if (!component.GetDataList(da, inputName, goos) || goos.Count == 0)
                return false;

            foreach (var goo in goos)
            {
                if (goo == null) continue;
                var geom = GH_Convert.ToGeometryBase(goo);
                if (geom != null)
                    geometry.Add(geom);
            }

            return geometry.Count > 0;
        }

        public static void CollectRefinements(AeroComponentBase component, IGH_DataAccess da,
            string inputName, List<RefinementRegion> refinements)
        {
            refinements.Clear();
            if (!component.InputHasData(inputName))
                return;

            var goos = new List<IGH_Goo>();
            if (!component.GetDataList(da, inputName, goos))
                return;

            foreach (var goo in goos)
            {
                if (TryUnwrapRefinement(goo, out var region))
                    refinements.Add(region);
            }
        }

        public static bool TryUnwrapRefinement(IGH_Goo goo, out RefinementRegion region)
        {
            region = null;
            if (goo == null)
                return false;

            if (goo is GH_ObjectWrapper wrapper && wrapper.Value is RefinementRegion rr)
            {
                region = rr;
                return true;
            }

            var script = goo.ScriptVariable();
            if (script is RefinementRegion direct)
            {
                region = direct;
                return true;
            }

            return false;
        }

        public static int ParseProblemCellCount(MeshHandle mesh)
        {
            if (mesh == null)
                return 0;

            var total = 0;
            foreach (var line in mesh.Report)
            {
                if (string.IsNullOrEmpty(line))
                    continue;

                var illegal = IllegalCellsPattern.Match(line);
                if (illegal.Success && int.TryParse(illegal.Groups[1].Value, out var count))
                    total += count;

                var failed = FailedChecksPattern.Match(line);
                if (failed.Success && int.TryParse(failed.Groups[1].Value, out var checks) && total == 0)
                    total = checks;
            }

            if (total == 0 && !mesh.IsValid)
                total = 1;

            return total;
        }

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
    }
}
