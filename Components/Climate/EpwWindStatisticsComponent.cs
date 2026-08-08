using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using AeroGH.Core;

namespace AeroGH.Components.Climate
{
    public class EpwWindStatisticsComponent : AeroComponentBase
    {
        public EpwWindStatisticsComponent()
            : base("EPW Wind Statistics", "EPWWind",
                   "Parse an EPW weather file into wind rose statistics.",
                   AeroCategories.Climate) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddText("EPW Path", "EPW", "Path to an .epw weather file.", InputTier.Primary);
            inputs.AddInteger("Directions", "N", "Number of wind rose sectors.",
                              InputTier.Optional, 16);
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddNumberParameter("Wind Rose Data", "Rose", "Directional wind rose data tree.",
                                        GH_ParamAccess.tree);
            pManager.AddNumberParameter("Direction Frequencies", "Freq", "Relative frequency per sector.",
                                        GH_ParamAccess.list);
            pManager.AddNumberParameter("Speeds", "Spd", "Hourly wind speeds (m/s).", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            if (!RequireInput("EPW Path"))
                return;

            string epwPath = null;
            if (!GetData(da, "EPW Path", ref epwPath) || string.IsNullOrWhiteSpace(epwPath))
            {
                ReportUnusableInput("EPW Path", "EPW Path was empty.");
                return;
            }

            if (!File.Exists(epwPath))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"EPW file not found: {epwPath}");
                return;
            }

            var sectorCount = 16;
            GetData(da, "Directions", ref sectorCount);
            if (sectorCount < 1)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Directions must be at least 1.");
                return;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(epwPath);
            }
            catch (Exception ex)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, ex.Message);
                return;
            }

            if (lines.Length <= 8)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "EPW file has no hourly data rows.");
                return;
            }

            var counts = new int[sectorCount];
            var speeds = new List<double>();
            var sectorWidth = 360.0 / sectorCount;

            for (var i = 8; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (string.IsNullOrEmpty(line)) continue;

                var parts = line.Split(',');
                if (parts.Length < 22) continue;

                if (!TryParseDouble(parts[20], out var direction)) continue;
                if (!TryParseDouble(parts[21], out var speed)) continue;

                speeds.Add(speed);
                if (speed <= 0.0) continue;

                direction = ((direction % 360.0) + 360.0) % 360.0;
                var sector = (int)Math.Floor(direction / sectorWidth);
                if (sector >= sectorCount) sector = sectorCount - 1;
                counts[sector]++;
            }

            var calmCount = speeds.Count(s => s <= 0.0);
            var activeCount = counts.Sum();
            var frequencies = new List<double>(sectorCount);
            for (var s = 0; s < sectorCount; s++)
                frequencies.Add(activeCount > 0 ? (double)counts[s] / activeCount : 0.0);

            var roseTree = new DataTree<double>();
            for (var s = 0; s < sectorCount; s++)
                roseTree.Add(frequencies[s], new GH_Path(0));
            for (var s = 0; s < sectorCount; s++)
                roseTree.Add((s + 0.5) * sectorWidth, new GH_Path(1));
            roseTree.Add(activeCount, new GH_Path(2));
            roseTree.Add(calmCount, new GH_Path(2));

            da.SetDataTree(0, roseTree);
            da.SetDataList(1, frequencies);
            da.SetDataList(2, speeds);
        }

        private static bool TryParseDouble(string text, out double value)
            => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("EPWWind");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.EpwWindStatistics);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
