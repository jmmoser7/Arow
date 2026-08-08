using AeroGH.Core;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>Finds an OpenFOAM installation (native, WSL, or Docker) and describes it.</summary>
    internal sealed class OpenFoamToolchain : IToolchainProbe
    {
        public bool IsAvailable(out string detail) => OpenFoamRunner.TryDetect(out _, out detail);

        public string Describe()
        {
            if (!OpenFoamRunner.TryDetect(out var info, out var detail))
                return detail ?? "OpenFOAM was not found.";

            var version = info.OpenFoamMajorVersion > 0 ? $" v{info.OpenFoamMajorVersion}" : string.Empty;
            return $"OpenFOAM{version} via {info.Backend}. {detail}".TrimEnd();
        }
    }
}
