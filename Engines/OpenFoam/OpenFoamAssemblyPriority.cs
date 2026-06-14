using AeroGH.Core;
using Grasshopper.Kernel;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>Registers the OpenFOAM solver provider when the assembly loads.</summary>
    public sealed class OpenFoamAssemblyPriority : GH_AssemblyPriority
    {
        public override GH_LoadingInstruction PriorityLoad()
        {
            SolverRegistry.Register(new OpenFoamProvider());
            return GH_LoadingInstruction.Proceed;
        }
    }
}
