using AeroGH.Core;
using Grasshopper.Kernel;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Registers the FluidX3D provider when the assembly loads.
    ///
    /// Registration is unconditional even though the engine may not be installed. The
    /// components ask the registry for a provider and then ask the provider whether it can
    /// run, which produces a message explaining what is missing; skipping registration would
    /// instead produce "no such engine", which tells the user nothing about how to fix it.
    /// </summary>
    public sealed class FluidX3dAssemblyPriority : GH_AssemblyPriority
    {
        public override GH_LoadingInstruction PriorityLoad()
        {
            SolverRegistry.Register(new FluidX3dProvider());
            return GH_LoadingInstruction.Proceed;
        }
    }
}
