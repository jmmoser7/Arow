using System.IO;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// Writes the OpenFOAM case: system/, constant/ and the 0/ initial fields.
    ///
    /// OpenFOAM is declarative, so emitting a case is just writing text and nothing has to
    /// be compiled or resolved. That is the whole of this engine's emit step, which is why
    /// it is thin here and substantial for an engine whose case is source code.
    /// </summary>
    internal sealed class OpenFoamCaseEmitter : ICaseEmitter
    {
        private readonly OpenFoamRunner _runner;

        public OpenFoamCaseEmitter(OpenFoamRunner runner)
        {
            _runner = runner;
        }

        public CaseArtifacts Emit(
            CaseIntent intent,
            DiscretizationPlan plan,
            BoundaryLayout boundaries,
            string caseDirectory,
            IProgressSink progress)
        {
            progress?.Report(0.05, "Writing OpenFOAM case dictionaries...");

            var setup = CaseSetup.FromIntent(intent);
            OpenFoamDictionaryWriter.WriteCase(
                setup, caseDirectory, progress, _runner.Runtime.OpenFoamMajorVersion);

            var artifacts = new CaseArtifacts { CaseDirectory = caseDirectory };

            if (Directory.Exists(caseDirectory))
            {
                foreach (var file in Directory.GetFiles(caseDirectory, "*", SearchOption.AllDirectories))
                    artifacts.Files.Add(file.Substring(caseDirectory.Length).TrimStart(Path.DirectorySeparatorChar));
            }

            if (boundaries != null)
                artifacts.Warnings.AddRange(boundaries.Unplaced);

            if (plan != null)
                artifacts.Warnings.AddRange(plan.Warnings);

            return artifacts;
        }
    }
}
