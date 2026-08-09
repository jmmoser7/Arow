using AeroGH.Core;
using Grasshopper.Kernel;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>Registers the FluidX3D solver provider when the assembly loads.</summary>
    public sealed class FluidX3dAssemblyPriority : GH_AssemblyPriority
    {
        public override GH_LoadingInstruction PriorityLoad()
        {
            SolverRegistry.Register(new FluidX3dProvider());
            return GH_LoadingInstruction.Proceed;
        }
    }
}
