using System.Collections.Generic;
using System.Linq;

namespace AeroGH.Core
{
    /// <summary>
    /// Process-wide registry of available <see cref="ISolverProvider"/>s. Engine
    /// assemblies register their provider once at load (typically from a
    /// GH_AssemblyPriority). Components resolve engines through this registry rather
    /// than referencing concrete providers, preserving the abstraction boundary.
    /// </summary>
    public static class SolverRegistry
    {
        private static readonly Dictionary<SolverEngine, ISolverProvider> Providers
            = new Dictionary<SolverEngine, ISolverProvider>();

        private static readonly object Gate = new object();

        public static void Register(ISolverProvider provider)
        {
            if (provider == null) return;
            lock (Gate)
            {
                Providers[provider.Engine] = provider;
            }
        }

        public static bool TryGet(SolverEngine engine, out ISolverProvider provider)
        {
            lock (Gate)
            {
                return Providers.TryGetValue(engine, out provider);
            }
        }

        /// <summary>Returns the provider for the engine, or null if none is registered.</summary>
        public static ISolverProvider Get(SolverEngine engine)
            => TryGet(engine, out var p) ? p : null;

        public static IReadOnlyList<ISolverProvider> All()
        {
            lock (Gate)
            {
                return Providers.Values.ToList();
            }
        }

        public static bool IsRegistered(SolverEngine engine)
        {
            lock (Gate)
            {
                return Providers.ContainsKey(engine);
            }
        }
    }
}
