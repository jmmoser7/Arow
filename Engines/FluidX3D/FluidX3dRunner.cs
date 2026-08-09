using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AeroGH.Engines.FluidX3D
{
    internal sealed class FluidX3dRuntimeInfo
    {
        public string ExecutablePath { get; set; }
        public int BridgeVersion { get; set; }
        public bool IsAvailable => !string.IsNullOrEmpty(ExecutablePath) && BridgeVersion > 0;
        public string Detail { get; set; }
    }

    internal sealed class FluidX3dRunResult
    {
        public int ExitCode { get; set; }
        public bool Cancelled { get; set; }
        public string Log { get; set; } = string.Empty;
    }

    /// <summary>
    /// Finds and drives the FluidX3D executable. AeroGH never links the engine: it runs
    /// a user-built binary carrying the AeroGH bridge setup, hands it a case folder
    /// through the environment, and reads its stdout for progress.
    /// </summary>
    internal sealed class FluidX3dRunner
    {
        /// <summary>Bridge protocol this build of AeroGH speaks. Bumped when case.cfg or the frame format changes.</summary>
        public const int ExpectedBridgeVersion = 1;

        public const string ExecutableEnvironmentVariable = "AEROGH_FLUIDX3D_EXE";
        public const string HomeEnvironmentVariable = "AEROGH_FLUIDX3D_HOME";
        public const string CaseEnvironmentVariable = "AEROGH_CASE";
        public const string ProbeEnvironmentVariable = "AEROGH_PROBE";

        private const string BridgeBanner = "AEROGH-BRIDGE v";
        private const int ProbeTimeoutMs = 30000;

        private static FluidX3dRuntimeInfo _cached;
        private static readonly object Gate = new object();

        public static void InvalidateCache()
        {
            lock (Gate) _cached = null;
        }

        public static FluidX3dRuntimeInfo Detect()
        {
            lock (Gate)
            {
                if (_cached != null && _cached.IsAvailable)
                    return _cached;

                _cached = DetectCore();
                return _cached;
            }
        }

        public static bool TryDetect(out FluidX3dRuntimeInfo info, out string detail)
        {
            info = Detect();
            detail = info.Detail;
            return info.IsAvailable;
        }

        private static FluidX3dRuntimeInfo DetectCore()
        {
            var candidates = CandidateExecutables().ToList();
            if (candidates.Count == 0)
            {
                return new FluidX3dRuntimeInfo
                {
                    Detail =
                        "FluidX3D was not found. Build it with the AeroGH bridge setup and either put the " +
                        $"executable on PATH or point {ExecutableEnvironmentVariable} at it. " +
                        "The Install Engines component prints the full build recipe.",
                };
            }

            string lastDetail = null;
            foreach (var candidate in candidates)
            {
                var version = ProbeBridgeVersion(candidate, out var probeDetail);
                if (version > 0)
                {
                    return new FluidX3dRuntimeInfo
                    {
                        ExecutablePath = candidate,
                        BridgeVersion = version,
                        Detail = version == ExpectedBridgeVersion
                            ? $"FluidX3D with AeroGH bridge v{version} ({candidate})."
                            : $"FluidX3D at {candidate} carries bridge v{version} but AeroGH expects " +
                              $"v{ExpectedBridgeVersion}. Re-copy aerogh/setup.cpp and rebuild.",
                    };
                }

                lastDetail = probeDetail;
            }

            return new FluidX3dRuntimeInfo
            {
                Detail =
                    $"Found FluidX3D at {candidates[0]}, but it does not carry the AeroGH bridge setup " +
                    "(the probe printed no bridge banner). Replace FluidX3D/src/setup.cpp with the copy " +
                    "AeroGH writes into <case>/aerogh/setup.cpp and rebuild." +
                    (string.IsNullOrWhiteSpace(lastDetail) ? string.Empty : " Probe said: " + lastDetail.Trim()),
            };
        }

        private static IEnumerable<string> CandidateExecutables()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = IsWindows
                ? new[] { "FluidX3D.exe" }
                : new[] { "FluidX3D", "FluidX3D.exe" };

            foreach (var path in ExplicitPaths())
            {
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && seen.Add(path))
                    yield return path;
            }

            foreach (var root in SearchRoots())
            {
                if (string.IsNullOrWhiteSpace(root))
                    continue;

                foreach (var name in names)
                {
                    foreach (var relative in new[] { name, Path.Combine("bin", name) })
                    {
                        var candidate = Path.Combine(root, relative);
                        if (File.Exists(candidate) && seen.Add(candidate))
                            yield return candidate;
                    }
                }
            }
        }

        private static IEnumerable<string> ExplicitPaths()
        {
            yield return Environment.GetEnvironmentVariable(ExecutableEnvironmentVariable);
            yield return Environment.GetEnvironmentVariable("FLUIDX3D_EXE");
        }

        private static IEnumerable<string> SearchRoots()
        {
            yield return Environment.GetEnvironmentVariable(HomeEnvironmentVariable);
            yield return Environment.GetEnvironmentVariable("FLUIDX3D_HOME");

            var localAppData = SafeFolder(Environment.SpecialFolder.LocalApplicationData);
            if (localAppData != null)
                yield return Path.Combine(localAppData, "AeroGH", "engines", "FluidX3D");

            var userProfile = SafeFolder(Environment.SpecialFolder.UserProfile);
            if (userProfile != null)
            {
                yield return Path.Combine(userProfile, "FluidX3D");
                yield return Path.Combine(userProfile, "source", "repos", "FluidX3D");
            }

            if (IsWindows)
            {
                yield return @"C:\FluidX3D";
                var programFiles = SafeFolder(Environment.SpecialFolder.ProgramFiles);
                if (programFiles != null)
                    yield return Path.Combine(programFiles, "FluidX3D");
            }
            else
            {
                yield return "/opt/FluidX3D";
                yield return "/usr/local/FluidX3D";
            }

            foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator))
            {
                yield return entry;
            }
        }

        private static string SafeFolder(Environment.SpecialFolder folder)
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                return string.IsNullOrWhiteSpace(path) ? null : path;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsWindows
            => Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <summary>
        /// Runs the executable with the probe flag set. The bridge prints its banner and
        /// exits before touching OpenCL, so this costs a process start and nothing more.
        /// A stock FluidX3D build would start its own demo instead, which is exactly the
        /// case the timeout and banner check are there to catch.
        /// </summary>
        private static int ProbeBridgeVersion(string executable, out string detail)
        {
            detail = null;
            try
            {
                var info = new ProcessStartInfo
                {
                    FileName = executable,
                    WorkingDirectory = Path.GetDirectoryName(executable) ?? Environment.CurrentDirectory,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                info.EnvironmentVariables[ProbeEnvironmentVariable] = "1";
                info.EnvironmentVariables[CaseEnvironmentVariable] = string.Empty;

                using (var process = Process.Start(info))
                {
                    if (process == null)
                        return 0;

                    var output = new StringBuilder();
                    process.OutputDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                    process.ErrorDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();

                    if (!process.WaitForExit(ProbeTimeoutMs))
                    {
                        KillProcess(process);
                        detail = "the executable did not exit when probed";
                        return 0;
                    }

                    process.WaitForExit();
                    detail = Tail(output.ToString());
                    return ParseBannerVersion(output.ToString());
                }
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return 0;
            }
        }

        private static int ParseBannerVersion(string output)
        {
            if (string.IsNullOrEmpty(output))
                return 0;

            var index = output.IndexOf(BridgeBanner, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return 0;

            var digits = new StringBuilder();
            for (var i = index + BridgeBanner.Length; i < output.Length && char.IsDigit(output[i]); i++)
                digits.Append(output[i]);

            return digits.Length > 0 && int.TryParse(digits.ToString(), out var version) ? version : 0;
        }

        // ---- running a case --------------------------------------------------

        /// <summary>Grace period for the bridge to notice stop.txt before the process is killed.</summary>
        private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Runs a case to completion. <paramref name="onLine"/> receives stdout/stderr
        /// lines and <paramref name="onTick"/> fires on every poll so the caller can
        /// drain frames without a thread of its own.
        /// </summary>
        public FluidX3dRunResult Run(
            string caseDirectory,
            Action<string> onLine,
            Action onTick,
            CancellationToken cancellation)
        {
            var runtime = Detect();
            if (!runtime.IsAvailable)
                throw new InvalidOperationException(runtime.Detail ?? "FluidX3D is not available.");

            var log = new StringBuilder();
            var stopFile = FluidX3dCaseWriter.StopFile(caseDirectory);
            TryDeleteStopFile(stopFile);

            var startInfo = new ProcessStartInfo
            {
                FileName = runtime.ExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(runtime.ExecutablePath) ?? caseDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.EnvironmentVariables[CaseEnvironmentVariable] = Path.GetFullPath(caseDirectory);
            startInfo.EnvironmentVariables.Remove(ProbeEnvironmentVariable);

            using (var process = new Process { StartInfo = startInfo })
            {
                void Capture(string line)
                {
                    if (line == null) return;
                    lock (log) log.AppendLine(line);
                    onLine?.Invoke(line);
                }

                process.OutputDataReceived += (_, e) => Capture(e.Data);
                process.ErrorDataReceived += (_, e) => Capture(e.Data);

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                DateTime? stopRequestedAt = null;
                while (!process.WaitForExit(40))
                {
                    onTick?.Invoke();

                    if (!cancellation.IsCancellationRequested)
                        continue;

                    if (stopRequestedAt == null)
                    {
                        // Ask for a clean stop first so the bridge can flush a final frame.
                        RequestStop(stopFile);
                        stopRequestedAt = DateTime.UtcNow;
                    }
                    else if (DateTime.UtcNow - stopRequestedAt.Value > StopGrace)
                    {
                        KillProcess(process);
                        break;
                    }
                }

                process.WaitForExit();
                onTick?.Invoke();
                TryDeleteStopFile(stopFile);

                return new FluidX3dRunResult
                {
                    ExitCode = SafeExitCode(process),
                    Cancelled = cancellation.IsCancellationRequested,
                    Log = log.ToString(),
                };
            }
        }

        public static void RequestStop(string stopFilePath)
        {
            try
            {
                var directory = Path.GetDirectoryName(stopFilePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                File.WriteAllText(stopFilePath, "stop");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void TryDeleteStopFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static int SafeExitCode(Process process)
        {
            try { return process.ExitCode; }
            catch { return -1; }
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

        private static string Tail(string text, int maxLines = 6)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var lines = text.Replace("\r\n", "\n").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return lines.Length <= maxLines
                ? string.Join(" | ", lines)
                : string.Join(" | ", lines.Skip(lines.Length - maxLines));
        }
    }
}
