using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AeroGH.Core;
using AeroGH.Engines;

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

        public OpenFoamRunResult RunCheck(string openFoamCommand, CancellationToken cancellation = default)
        {
            var runtime = EnsureRuntime();
            if (runtime.Backend == OpenFoamBackendKind.Wsl)
                return RunRawWsl(BuildProbeScript(openFoamCommand), null, cancellation);

            if (runtime.Backend == OpenFoamBackendKind.BlueCfd)
                return RunRawBlueCfd(BuildBlueCfdProbe(openFoamCommand), null, cancellation);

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
                    "bash -lc " + OpenFoamPathTranslator.BashQuote(BuildProbeScript("which simpleFoam")),
                    null,
                    CancellationToken.None,
                    30000);

                if (probe.ExitCode != 0 || string.IsNullOrWhiteSpace(probe.StandardOutput))
                    return null;

                var foamPath = probe.StandardOutput.Trim().Split('\n').Last().Trim();
                var bashrc = ExtractBashrcFromProbe(probe.StandardOutput, probe.StandardError);

                return new OpenFoamRuntimeInfo
                {
                    Backend = OpenFoamBackendKind.Wsl,
                    BashPath = "wsl",
                    OpenFoamBashrc = bashrc,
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
                    var candidates = new[]
                    {
                        Path.Combine(root, "msys64", "home", "ofuser", "blueCFD-Core", "OpenFOAM.bat"),
                        Path.Combine(root, "OpenFOAM.bat"),
                        Path.Combine(root, "msys64", "blueCFD-Core.bat"),
                    };

                    var bat = candidates.FirstOrDefault(File.Exists);
                    if (bat == null)
                        continue;

                    var bash = Path.Combine(root, "msys64", "usr", "bin", "bash.exe");
                    if (!File.Exists(bash))
                        bash = "bash";

                    var probeCmd = BuildBlueCfdProbe("which simpleFoam");
                    var probe = RunProcess(bash, $"-lc \"{OpenFoamPathTranslator.CmdEscape(probeCmd)}\"", null, CancellationToken.None, 45000);
                    if (probe.ExitCode != 0 || probe.CombinedLog.IndexOf("simpleFoam", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    return new OpenFoamRuntimeInfo
                    {
                        Backend = OpenFoamBackendKind.BlueCfd,
                        BlueCfdRoot = root,
                        BlueCfdBat = bat,
                        BashPath = bash,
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
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };

                process.OutputDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    stdout.AppendLine(e.Data);
                    progress?.Log(e.Data);
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data == null) return;
                    stderr.AppendLine(e.Data);
                    progress?.Log(e.Data);
                };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                using (var reg = cancellation.Register(() => KillProcess(process)))
                {
                    if (timeoutMs == Timeout.Infinite)
                        process.WaitForExit();
                    else if (!process.WaitForExit(timeoutMs))
                        KillProcess(process);
                }

                process.WaitForExit();

                return new OpenFoamRunResult
                {
                    ExitCode = process.ExitCode,
                    StandardOutput = stdout.ToString(),
                    StandardError = stderr.ToString(),
                    Cancelled = cancellation.IsCancellationRequested && process.HasExited,
                };
            }
        }

        private static void KillProcess(Process process)
        {
            try
            {
                if (process == null || process.HasExited)
                    return;
#if NETFRAMEWORK
                process.Kill();
#else
                process.Kill(entireProcessTree: true);
#endif
            }
            catch
            {
                // best effort
            }
        }
    }
}
