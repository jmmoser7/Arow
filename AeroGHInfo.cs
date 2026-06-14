using System;
using System.Drawing;
using Grasshopper.Kernel;

namespace AeroGH
{
    public class AeroGHInfo : GH_AssemblyInfo
    {
        public override string Name => "AeroGH";

        public override Bitmap Icon => null;

        public override string Description =>
            "Elegant early-stage CFD for Grasshopper: pedestrian/urban wind, terrain, " +
            "buoyancy-driven natural ventilation, and particle-streamer visualization, " +
            "wrapping an engine-agnostic solver abstraction (OpenFOAM validated track).";

        public override Guid Id => new Guid("8427ea6f-ef69-4846-9508-61c027ffd0db");

        public override string AuthorName => "AeroGH Authors";

        public override string AuthorContact => "";

        public override string AssemblyVersion => GetType().Assembly.GetName().Version.ToString();
    }
}
