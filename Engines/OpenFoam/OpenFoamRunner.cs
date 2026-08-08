using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AeroGH.Core;
using AeroGH.Engines;
using AeroGH.Engines.Common;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// Runs OpenFOAM CLI commands through WSL or blueCFD-Core, capturing output and
    /// honouring cancellation by killing the child process tree.
    /// </summary>
    internal sealed class OpenFoamRunner
    {
        private static OpenFoamRuntimeInfo _cachedRuntime;
        private static readonly object RuntimeLock = new object();

        public OpenFoamRuntimeInfo Runtime => EnsureRuntime();

        public static bool TryDetect(out OpenFoamRuntimeInfo info, out string detail)
        {
            info = DetectRuntime();
            if (info.Backend == OpenFoamBackendKind.None)
            {
                detail = info.Detail ?? "OpenFOAM was not found.";
                return false;
            }

            detail = info.Detail;
            return true;
        }

        public OpenFoamRunResult Run(
            string caseDirectory,
            string openFoamCommand,
            IProgressSink progress,
            CancellationToken cancellation,
            string label = null)
        {
            var runtime = EnsureRuntime();
            if (runtime.Backend == OpenFoamBackendKind.None)
                throw new InvalidOperationException(runtime.Detail ?? "OpenFOAM is not available.");

            progress?.Report(0, label ?? openFoamCommand);
            var result = runtime.Backend == OpenFoamBackendKind.Wsl
                ? RunWsl(caseDirectory, openFoamCommand, progress, cancellation)
                : RunBlueCfd(caseDirectory, openFoamCommand, progress, cancellation);

            return result;
        }

        /// <summary>
        /// The command that runs <paramref name="app"/> on <paramref name="cores"/> ranks, or
        /// null when this installation cannot run in parallel. blueCFD's setvars does not put
        /// MS-MPI on PATH, so the launcher is invoked by absolute path.
        /// </summary>
        public string TryBuildParallelCommand(string app, int cores)
        {
            if (cores < 2 || string.IsNullOrWhiteSpace(app))
                return null;

            var runtime = EnsureRuntime();
            if (runtime.Backend == OpenFoamBackendKind.Wsl)
                return $"mpirun -np {cores} {app} -parallel";

            if (string.IsNullOrEmpty(runtime.MpiRunPath) || !File.Exists(runtime.MpiRunPath))
                return null;
            if (string.IsNullOrEmpty(runtime.MpiLibDirectory) || !Directory.Exists(runtime.MpiLibDirectory))
                return null;

            // !PATH! rather than %PATH%: cmd expands percent variables once for the whole
            // command line, which would be before setvars has run. RunProcess turns on
            // delayed expansion when it sees the exclamation marks.
            var mpiBin = Path.GetDirectoryName(runtime.MpiRunPath);
            return $"set PATH={runtime.MpiLibDirectory};{mpiBin};!PATH! && " +
                   $"mpirun -np {cores} {app} -parallel";
        }

        /// <summary>MS-MPI ships inside blueCFD's ThirdParty tree rather than on PATH.</summary>
        private static string FindMpiRun(string root)
        {
            try
            {
                var thirdParty = Directory.GetDirectories(root, "ThirdParty*").FirstOrDefault();
                if (thirdParty == null)
                    return null;

                return Directory
                    .EnumerateFiles(thirdParty, "mpirun.exe", SearchOption.AllDirectories)
                    .FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The lib directory holding the MPI (not dummy) build of libPstream.</summary>
        private static string FindMpiLibDirectory(string root)
        {
            try
            {
                var project = Directory.GetDirectories(root, "OpenFOAM-*").FirstOrDefault();
                if (project == null)
                    return null;

                var platforms = Path.Combine(project, "platforms");
                if (!Directory.Exists(platforms))
                    return null;

                return Directory
                    .EnumerateFiles(platforms, "libPstream.dll", SearchOption.AllDirectories)
                    .Select(Path.GetDirectoryName)
                    .FirstOrDefault(d => !string.Equals(Path.GetFileName(d), "dummy", StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return null;
            }
        }

        public OpenFoamRunResult RunCheck(string openFoamCommand, CancellationToken cancellation = default)
        {
            var runtime = EnsureRuntime();
            if (runtime.Backend == OpenFoamBackendKind.Wsl)
                return RunRawWsl(BuildProbeScript(openFoamCommand), null, cancellation);

            if (runtime.Backend == OpenFoamBackendKind.BlueCfd)
            {
                if (runtime.PreferSetvarsCmd && !string.IsNullOrEmpty(runtime.BlueCfdBat))
                {
                    return RunProcess(
                        "cmd.exe",
                        "/c call \"" + runtime.BlueCfdBat + "\" && " + openFoamCommand,
                        null,
                        cancellation,
                        60000);
                }

                return RunRawBlueCfd(BuildBlueCfdProbe(openFoamCommand), null, cancellation);
            }

            return new OpenFoamRunResult { ExitCode = 1, StandardError = runtime.Detail };
        }

        private OpenFoamRuntimeInfo EnsureRuntime()
        {
            lock (RuntimeLock)
            {
                if (_cachedRuntime != null && _cachedRuntime.Backend != OpenFoamBackendKind.None)
                    return _cachedRuntime;

                _cachedRuntime = DetectRuntime();
                return _cachedRuntime;
            }
        }

        internal static void InvalidateCache() => _cachedRuntime = null;

        private static OpenFoamRuntimeInfo DetectRuntime()
        {
            var wsl = TryDetectWsl();
            if (wsl != null)
                return wsl;

            var blue = TryDetectBlueCfd();
            if (blue != null)
                return blue;

            return new OpenFoamRuntimeInfo
            {
                Backend = OpenFoamBackendKind.None,
                Detail =
                    "OpenFOAM was not found. Install OpenFOAM in WSL (Ubuntu: add the OpenFOAM apt repo, " +
                    "then `sudo apt install openfoam-default`) or install blueCFD-Core under " +
                    "C:\\Program Files\\blueCFD-Core*. Use the Install Engines component for step-by-step guidance.",
            };
        }

        private static OpenFoamRuntimeInfo TryDetectWsl()
        {
            try
            {
                var ping = RunProcess("wsl", "--status", null, CancellationToken.None, 15000);
                if (ping.ExitCode != 0 && ping.CombinedLog.IndexOf("WSL", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    ping = RunProcess("wsl", "-e true", null, CancellationToken.None, 15000);
                    if (ping.ExitCode != 0)
                        return null;
                }

                var probe = RunProcess(
                    "wsl",
                    "bash -lc " + OpenFoamPathTranslator.BashQuote(
                        BuildProbeScript("which foamRun 2>/dev/null || which simpleFoam")),
                    null,
                    CancellationToken.None,
                    30000);

                var combined = (probe.StandardOutput ?? string.Empty) + "\n" + (probe.StandardError ?? string.Empty);
                var hasSolver = combined.IndexOf("foamRun", StringComparison.OrdinalIgnoreCase) >= 0
                                || combined.IndexOf("simpleFoam", StringComparison.OrdinalIgnoreCase) >= 0;
                if (probe.ExitCode != 0 || !hasSolver)
                    return null;

                var foamPath = probe.StandardOutput.Trim().Split('\n').Last().Trim();
                var bashrc = ExtractBashrcFromProbe(probe.StandardOutput, probe.StandardError);
                var major = GuessOpenFoamMajorFromText(combined);

                return new OpenFoamRuntimeInfo
                {
                    Backend = OpenFoamBackendKind.Wsl,
                    BashPath = "wsl",
                    OpenFoamBashrc = bashrc,
                    OpenFoamMajorVersion = major,
                    Detail = $"OpenFOAM via WSL ({foamPath}).",
                };
            }
            catch
            {
                return null;
            }
        }

        private static string ExtractBashrcFromProbe(string stdout, string stderr)
        {
            foreach (var line in (stdout + "\n" + stderr).Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("/opt/openfoam", StringComparison.Ordinal) && t.EndsWith("/etc/bashrc", StringComparison.Ordinal))
                    return t;
            }

            return "/opt/openfoam*/etc/bashrc";
        }

        private static OpenFoamRuntimeInfo TryDetectBlueCfd()
        {
            try
            {
                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!Directory.Exists(programFiles))
                    return null;

                var roots = Directory.GetDirectories(programFiles, "blueCFD-Core*")
                    .OrderByDescending(Directory.GetLastWriteTimeUtc)
                    .ToArray();

                foreach (var root in roots)
                {
                    var major = GuessOpenFoamMajorFromRoot(root);

                    // blueCFD-Core 2024+: setvars_OF*.bat + platforms/*/bin/foamRun.exe
                    var setvars = Directory.GetFiles(root, "setvars_OF*.bat")
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (setvars != null)
                    {
                        var foamRunExe = FindPlatformBinary(root, "foamRun.exe");
                        var blockMeshExe = FindPlatformBinary(root, "blockMesh.exe");
                        if (foamRunExe != null || blockMeshExe != null)
                        {
                            var probe = RunProcess(
                                "cmd.exe",
                                "/c call \"" + setvars + "\" && where foamRun",
                                null,
                                CancellationToken.None,
                                60000);
                            var ok = probe.ExitCode == 0
                                     && probe.CombinedLog.IndexOf("foamRun", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!ok && foamRunExe != null && File.Exists(foamRunExe))
                                ok = true;

                            if (ok)
                            {
                                return new OpenFoamRuntimeInfo
                                {
                                    Backend = OpenFoamBackendKind.BlueCfd,
                                    BlueCfdRoot = root,
                                    BlueCfdBat = setvars,
                                    BashPath = "cmd.exe",
                                    PreferSetvarsCmd = true,
                                    OpenFoamMajorVersion = major > 0 ? major : 12,
                                    MpiRunPath = FindMpiRun(root),
                                    MpiLibDirectory = FindMpiLibDirectory(root),
                                    Detail = $"OpenFOAM via blueCFD-Core setvars ({root}).",
                                };
                            }
                        }
                    }

                    var candidates = new[]
                    {
                        Path.Combine(root, "msys64", "home", "ofuser", "blueCFD-Core", "OpenFOAM.bat"),
                        Path.Combine(root, "OpenFOAM.bat"),
                        Path.Combine(root, "msys64", "blueCFD-Core.bat"),
                        Path.Combine(root, "blueCFD-Core_MSys2_mingw64.bat"),
                    };

                    var bat = candidates.FirstOrDefault(File.Exists);
                    if (bat == null)
                        continue;

                    var bash = Path.Combine(root, "msys64", "usr", "bin", "bash.exe");
                    if (!File.Exists(bash))
                        bash = "bash";

                    var probeCmd = BuildBlueCfdProbe("which foamRun 2>/dev/null || which simpleFoam");
                    var probeBash = RunProcess(bash, $"-lc \"{OpenFoamPathTranslator.CmdEscape(probeCmd)}\"", null, CancellationToken.None, 45000);
                    var log = probeBash.CombinedLog ?? string.Empty;
                    var hasSolver = log.IndexOf("foamRun", StringComparison.OrdinalIgnoreCase) >= 0
                                    || log.IndexOf("simpleFoam", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (probeBash.ExitCode != 0 || !hasSolver)
                        continue;

                    return new OpenFoamRuntimeInfo
                    {
                        Backend = OpenFoamBackendKind.BlueCfd,
                        BlueCfdRoot = root,
                        BlueCfdBat = bat,
                        BashPath = bash,
                        OpenFoamMajorVersion = major,
                        Detail = $"OpenFOAM via blueCFD-Core ({root}).",
                    };
                }
            }
            catch
            {
                // fall through
            }

            return null;
        }

        private static string FindPlatformBinary(string root, string fileName)
        {
            try
            {
                return Directory.GetFiles(root, fileName, SearchOption.AllDirectories)
                    .FirstOrDefault(p => p.IndexOf($"{Path.DirectorySeparatorChar}platforms{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0
                                         || p.IndexOf("/platforms/", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            catch
            {
                return null;
            }
        }

        private static int GuessOpenFoamMajorFromRoot(string root)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(root, "OpenFOAM-*"))
                {
                    var name = Path.GetFileName(dir);
                    var dash = name.LastIndexOf('-');
                    if (dash < 0 || dash + 1 >= name.Length) continue;
                    if (int.TryParse(name.Substring(dash + 1).Split('.')[0], out var major) && major > 0)
                        return major;
                }
            }
            catch
            {
                // ignore
            }

            return 0;
        }

        private static int GuessOpenFoamMajorFromText(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            // Match /opt/openfoam12 or OpenFOAM-12
            foreach (var token in new[] { "openfoam12", "OpenFOAM-12", "openfoam-12" })
            {
                if (text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                    return 12;
            }

            return 0;
        }

        private static string BuildProbeScript(string command)
        {
            return "set -e; " +
                   "for rc in /opt/openfoam*/etc/bashrc /usr/lib/openfoam/openfoam*/etc/bashrc; do " +
                   "  if [ -f \"$rc\" ]; then source \"$rc\"; echo \"$rc\"; break; fi; " +
                   "done; " +
                   command;
        }

        private static string BuildBlueCfdProbe(string command)
        {
            return "source /etc/profile.d/blueCFD-Core.sh 2>/dev/null || true; " +
                   "for rc in /opt/openfoam*/etc/bashrc; do " +
                   "  if [ -f \"$rc\" ]; then source \"$rc\"; break; fi; " +
                   "done; " +
                   command;
        }

        private OpenFoamRunResult RunWsl(
            string caseDirectory,
            string openFoamCommand,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            var wslCase = OpenFoamPathTranslator.ToWsl(caseDirectory);
            var script = BuildCaseScript(Runtime.OpenFoamBashrc, wslCase, openFoamCommand);
            return RunRawWsl(script, progress, cancellation);
        }

        private OpenFoamRunResult RunBlueCfd(
            string caseDirectory,
            string openFoamCommand,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            if (Runtime.PreferSetvarsCmd && !string.IsNullOrEmpty(Runtime.BlueCfdBat))
            {
                // blueCFD-Core 2024 exposes a working Windows CMD environment via setvars_OF*.bat.
                // Commands that need to extend PATH after setvars ran use !VAR! and therefore
                // need delayed expansion switched on.
                var delayed = openFoamCommand.IndexOf('!') >= 0 ? "/v:on " : string.Empty;
                var args = delayed + "/c call \"" + Runtime.BlueCfdBat + "\" && cd /d \"" + caseDirectory + "\" && " + openFoamCommand;
                return RunProcess("cmd.exe", args, progress, cancellation, Timeout.Infinite);
            }

            var wslCase = caseDirectory.Replace('\\', '/');
            var inner = BuildCaseScript(null, wslCase, openFoamCommand);
            var wrapped = BuildBlueCfdProbe(inner);
            return RunRawBlueCfd(wrapped, progress, cancellation);
        }

        private static string BuildCaseScript(string bashrcGlob, string casePath, string command)
        {
            var sb = new StringBuilder();
            sb.Append("set -e; ");
            if (!string.IsNullOrEmpty(bashrcGlob))
            {
                if (bashrcGlob.Contains("*"))
                    sb.Append("source $(ls -d ").Append(bashrcGlob.Replace("*", "*")).Append(" 2>/dev/null | head -1); ");
                else
                    sb.Append("source ").Append(bashrcGlob).Append("; ");
            }
            else
            {
                sb.Append("for rc in /opt/openfoam*/etc/bashrc; do ")
                  .Append("if [ -f \"$rc\" ]; then source \"$rc\"; break; fi; done; ");
            }

            sb.Append("cd ").Append(OpenFoamPathTranslator.BashQuote(casePath)).Append("; ");
            sb.Append(command);
            return sb.ToString();
        }

        private OpenFoamRunResult RunRawWsl(string bashScript, IProgressSink progress, CancellationToken cancellation)
            => RunProcess("wsl", "bash -lc " + OpenFoamPathTranslator.BashQuote(bashScript), progress, cancellation, Timeout.Infinite);

        private OpenFoamRunResult RunRawBlueCfd(string bashScript, IProgressSink progress, CancellationToken cancellation)
            => RunProcess(Runtime.BashPath, $"-lc \"{OpenFoamPathTranslator.CmdEscape(bashScript)}\"", progress, cancellation, Timeout.Infinite);

        private static OpenFoamRunResult RunProcess(
            string fileName,
            string arguments,
            IProgressSink progress,
            CancellationToken cancellation,
            int timeoutMs)
        {
            var result = ProcessRunner.Run(fileName, arguments, null, progress, cancellation, timeoutMs);

            return new OpenFoamRunResult
            {
                ExitCode = result.ExitCode,
                StandardOutput = result.StandardOutput,
                StandardError = result.StandardError,
                Cancelled = result.Cancelled,
            };
        }
    }
}
