using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AeroGH.Core;
using AeroGH.Engines.Common;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>How FluidX3D is built and run on this machine.</summary>
    internal enum FluidX3dHostKind
    {
        None = 0,
        /// <summary>Compiled and run inside a WSL distribution.</summary>
        Wsl = 1,
        /// <summary>Compiled and run directly with a local shell (Linux or macOS).</summary>
        NativeUnix = 2,
        /// <summary>Compiled and run as a Windows executable, with no shell in between.</summary>
        NativeWindows = 3,
    }

    /// <summary>Everything found about the FluidX3D installation.</summary>
    internal sealed class FluidX3dRuntimeInfo
    {
        public FluidX3dHostKind Host { get; set; }

        /// <summary>Windows-side path of the FluidX3D source tree.</summary>
        public string SourceRoot { get; set; }

        /// <summary>The same tree as the build shell sees it.</summary>
        public string ShellSourceRoot { get; set; }

        /// <summary>The C++ compiler to invoke, when the host needs one named explicitly.</summary>
        public string CompilerPath { get; set; }

        public bool HasCompiler { get; set; }
        public bool HasOpenCl { get; set; }

        /// <summary>What the OpenCL loader reported, when it could be queried.</summary>
        public string OpenClDetail { get; set; }

        public string CompilerDetail { get; set; }

        /// <summary>Why the toolchain is unusable, or a summary of what was found.</summary>
        public string Detail { get; set; }

        public bool IsUsable => Host != FluidX3dHostKind.None && HasCompiler && HasOpenCl &&
                                !string.IsNullOrEmpty(SourceRoot);
    }

    /// <summary>
    /// Locates the pieces FluidX3D needs: its source tree, a C++17 compiler, and an OpenCL
    /// runtime with a device attached.
    ///
    /// Unlike OpenFOAM there is nothing to install to a known location. FluidX3D is a
    /// source tree that gets recompiled for each configuration, so "is it available" means
    /// "can we build it here", and each of the three pieces fails in a way the user has to
    /// fix differently. They are probed and reported separately for that reason.
    /// </summary>
    internal sealed class FluidX3dToolchain : IToolchainProbe
    {
        private static readonly object Gate = new object();
        private static FluidX3dRuntimeInfo _cached;

        /// <summary>The compiler looked for on Windows. MinGW-w64 builds this checkout unmodified.</summary>
        private const string CompilerFileName = "g++.exe";

        /// <summary>Files that must exist for a directory to be a FluidX3D checkout.</summary>
        private static readonly string[] TreeMarkers =
        {
            Path.Combine("src", "defines.hpp"),
            Path.Combine("src", "setup.cpp"),
            "make.sh",
        };

        public FluidX3dRuntimeInfo Runtime => Detect(false);

        public bool IsAvailable(out string detail)
        {
            var info = Detect(false);
            detail = info.Detail;
            return info.IsUsable;
        }

        public string Describe() => Detect(true).Detail;

        /// <summary>Forget the cached probe, after the user points at a different tree.</summary>
        public static void Invalidate()
        {
            lock (Gate) _cached = null;
        }

        /// <summary>
        /// Record where FluidX3D lives. Returns false with an explanation when the path is
        /// not actually a checkout, which is much more useful than failing at compile time
        /// with a missing-header error.
        /// </summary>
        public static bool Configure(string sourceRoot, out string detail)
        {
            if (string.IsNullOrWhiteSpace(sourceRoot))
            {
                EngineSettingsStore.Set(EngineSettingsStore.FluidX3dRoot, null);
                Invalidate();
                detail = "Cleared the configured FluidX3D location.";
                return true;
            }

            var full = Path.GetFullPath(sourceRoot.Trim());

            if (!Directory.Exists(full))
            {
                detail = $"No such directory: {full}";
                return false;
            }

            var missing = TreeMarkers.Where(marker => !File.Exists(Path.Combine(full, marker))).ToList();
            if (missing.Count > 0)
            {
                detail =
                    $"{full} does not look like a FluidX3D checkout: missing {string.Join(", ", missing)}. " +
                    "Point at the top level of the cloned repository.";
                return false;
            }

            EngineSettingsStore.Set(EngineSettingsStore.FluidX3dRoot, full);
            Invalidate();
            detail = $"FluidX3D source tree set to {full}.";
            return true;
        }

        // ---- probing -----------------------------------------------------------

        private static FluidX3dRuntimeInfo Detect(bool verbose)
        {
            lock (Gate)
            {
                if (_cached != null && !verbose)
                    return _cached;

                var info = new FluidX3dRuntimeInfo
                {
                    SourceRoot = FindSourceRoot(),
                };

                info.Host = DetectHost(info);
                if (info.Host != FluidX3dHostKind.None)
                {
                    info.ShellSourceRoot = ToShellPath(info.Host, info.SourceRoot);
                    ProbeCompiler(info);
                    ProbeOpenCl(info);
                }

                info.Detail = Summarize(info);

                _cached = info;
                return info;
            }
        }

        /// <summary>
        /// Where the source tree is: what the user configured, then the environment
        /// variable, then the handful of places people actually clone things.
        /// </summary>
        private static string FindSourceRoot()
        {
            var candidates = new List<string>
            {
                EngineSettingsStore.Get(EngineSettingsStore.FluidX3dRoot),
                Environment.GetEnvironmentVariable("FLUIDX3D_ROOT"),
            };

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                candidates.Add(Path.Combine(home, "FluidX3D"));
                candidates.Add(Path.Combine(home, "source", "FluidX3D"));
                candidates.Add(Path.Combine(home, "source", "repos", "FluidX3D"));
                candidates.Add(Path.Combine(home, "git", "FluidX3D"));
            }

            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;

                try
                {
                    var full = Path.GetFullPath(candidate);
                    if (Directory.Exists(full) && TreeMarkers.All(m => File.Exists(Path.Combine(full, m))))
                        return full;
                }
                catch
                {
                    // A malformed configured path should not stop the search.
                }
            }

            return null;
        }

        /// <summary>
        /// Decide where the build happens.
        ///
        /// On Windows a native compiler is preferred over WSL, and not merely as a convenience:
        /// WSL cannot reach the GPU. Nvidia's WSL driver exposes CUDA and DirectX to the distro
        /// but no OpenCL ICD, so a build inside WSL finds only whatever CPU runtime is installed
        /// there and runs an order of magnitude slower. Compiling on the Windows side is the
        /// only arrangement in which this engine uses the hardware it was written for, so a
        /// usable Windows compiler wins whenever one is present, and WSL is the fallback.
        /// </summary>
        private static FluidX3dHostKind DetectHost(FluidX3dRuntimeInfo info)
        {
            if (Path.DirectorySeparatorChar == '/')
                return FluidX3dHostKind.NativeUnix;

            info.CompilerPath = FindWindowsCompiler();
            if (!string.IsNullOrEmpty(info.CompilerPath))
                return FluidX3dHostKind.NativeWindows;

            try
            {
                var ping = ProcessRunner.Run("wsl", "-e true", null, null, CancellationToken.None, 15000);
                if (ping.ExitCode == 0)
                    return FluidX3dHostKind.Wsl;
            }
            catch
            {
                // wsl.exe not present at all
            }

            info.Detail =
                "FluidX3D needs a C++ compiler. On Windows, install a MinGW-w64 toolchain such as w64devkit " +
                "(https://github.com/skeeto/w64devkit/releases) to build against the GPU, or install WSL " +
                "(`wsl --install`) for a CPU-only build.";
            return FluidX3dHostKind.None;
        }

        /// <summary>
        /// Where a Windows C++ compiler might be.
        ///
        /// There is no install location to look in, because the toolchains people use here are
        /// unpacked rather than installed: w64devkit is a self-extracting archive and MSYS2 puts
        /// its compilers under whichever environment was chosen. So the configured path comes
        /// first, then the environment, then PATH, and only then the handful of places those two
        /// land by default.
        /// </summary>
        private static string FindWindowsCompiler()
        {
            foreach (var candidate in WindowsCompilerCandidates())
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;

                try
                {
                    var full = Path.GetFullPath(candidate.Trim());
                    if (File.Exists(full))
                        return full;
                }
                catch
                {
                    // A malformed PATH entry should not stop the search.
                }
            }

            return null;
        }

        private static IEnumerable<string> WindowsCompilerCandidates()
        {
            yield return EngineSettingsStore.Get(EngineSettingsStore.FluidX3dCompiler);
            yield return Environment.GetEnvironmentVariable("FLUIDX3D_CXX");

            var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var directory in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                yield return Path.Combine(directory.Trim(), CompilerFileName);
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            var roots = new List<string>();
            if (!string.IsNullOrEmpty(home)) roots.Add(Path.Combine(home, "tools", "w64devkit"));
            if (!string.IsNullOrEmpty(programs)) roots.Add(Path.Combine(programs, "Programs", "w64devkit"));
            roots.Add(@"C:\w64devkit");
            roots.Add(@"C:\msys64\ucrt64");
            roots.Add(@"C:\msys64\mingw64");
            roots.Add(@"C:\mingw64");

            foreach (var root in roots)
                yield return Path.Combine(root, "bin", CompilerFileName);
        }

        private static void ProbeCompiler(FluidX3dRuntimeInfo info)
        {
            if (info.Host == FluidX3dHostKind.NativeWindows)
            {
                ProbeWindowsCompiler(info);
                return;
            }

            var probe = RunShell(info.Host, "g++ --version 2>/dev/null | head -n 1", CancellationToken.None, 20000);
            var line = FirstLine(probe.StandardOutput);

            info.HasCompiler = probe.ExitCode == 0 && !string.IsNullOrWhiteSpace(line);
            info.CompilerDetail = info.HasCompiler
                ? line
                : "g++ was not found. Install it (Ubuntu: `sudo apt install g++ make`).";
        }

        private static void ProbeWindowsCompiler(FluidX3dRuntimeInfo info)
        {
            try
            {
                var probe = ProcessRunner.Run(
                    info.CompilerPath, "--version", null, null, CancellationToken.None, 20000);

                var line = FirstLine(probe.StandardOutput);

                info.HasCompiler = probe.ExitCode == 0 && !string.IsNullOrWhiteSpace(line);
                info.CompilerDetail = info.HasCompiler
                    ? $"{line} at {info.CompilerPath}"
                    : $"{info.CompilerPath} is present but did not run.";
            }
            catch (Exception ex)
            {
                info.HasCompiler = false;
                info.CompilerDetail = $"{info.CompilerPath} could not be started: {ex.Message}";
            }
        }

        /// <summary>
        /// OpenCL needs both the loader to link against and an actual device to run on.
        /// A machine with headers but no ICD compiles fine and then fails at launch, so
        /// both are checked and reported separately.
        /// </summary>
        private static void ProbeOpenCl(FluidX3dRuntimeInfo info)
        {
            if (info.Host == FluidX3dHostKind.NativeWindows)
            {
                ProbeWindowsOpenCl(info);
                return;
            }

            var hasLoader = RunShell(
                info.Host,
                "ls /usr/lib/x86_64-linux-gnu/libOpenCL.so* /usr/lib/libOpenCL.so* 2>/dev/null | head -n 1",
                CancellationToken.None, 20000);

            var loaderPath = FirstLine(hasLoader.StandardOutput);

            var devices = RunShell(
                info.Host,
                "clinfo --list 2>/dev/null || clinfo 2>/dev/null | grep -i 'Device Name' | head -n 4",
                CancellationToken.None, 30000);

            var deviceText = (devices.StandardOutput ?? string.Empty).Trim();

            info.HasOpenCl = !string.IsNullOrWhiteSpace(loaderPath);

            if (!info.HasOpenCl)
            {
                info.OpenClDetail =
                    "No OpenCL loader found. Install it (Ubuntu: `sudo apt install ocl-icd-opencl-dev clinfo`) " +
                    "plus your GPU vendor's OpenCL runtime.";
                return;
            }

            info.OpenClDetail = string.IsNullOrWhiteSpace(deviceText)
                ? $"OpenCL loader at {loaderPath}, but no devices were listed. Install a GPU runtime, " +
                  "or a CPU one such as POCL, or the run will start and find nothing to execute on."
                : $"OpenCL loader at {loaderPath}. Devices:\n  {deviceText.Replace("\n", "\n  ")}";
        }

        /// <summary>
        /// The Windows loader is queried through the API rather than a command, because there
        /// is no clinfo to install here and the answer wanted - which devices exist - is two
        /// calls away.
        /// </summary>
        private static void ProbeWindowsOpenCl(FluidX3dRuntimeInfo info)
        {
            var devices = WindowsOpenCl.TryListDevices();

            if (devices == null)
            {
                info.HasOpenCl = false;
                info.OpenClDetail =
                    "OpenCL.dll could not be loaded, so there is no OpenCL on this machine. Install the GPU " +
                    "vendor's Windows driver, which contains the runtime.";
                return;
            }

            info.HasOpenCl = devices.Count > 0;
            info.OpenClDetail = info.HasOpenCl
                ? "Devices:\n  " + string.Join("\n  ", devices)
                : "The OpenCL loader is present but reported no devices. Install the GPU vendor's Windows " +
                  "driver, or the run will start and find nothing to execute on.";
        }

        private static string Summarize(FluidX3dRuntimeInfo info)
        {
            var sb = new StringBuilder();

            if (info.Host == FluidX3dHostKind.None)
            {
                return info.Detail ??
                       "FluidX3D needs a C++ compiler and an OpenCL device. Install a MinGW-w64 toolchain " +
                       "such as w64devkit for a GPU build, or WSL (`wsl --install`) for a CPU-only one.";
            }

            if (string.IsNullOrEmpty(info.SourceRoot))
            {
                return
                    "The FluidX3D source tree has not been located. Clone it " +
                    "(`git clone https://github.com/ProjectPhysX/FluidX3D`) and set the Source Path input " +
                    "on the Install Engines component to the top level of the clone.";
            }

            sb.AppendLine($"Source tree: {info.SourceRoot}");
            sb.AppendLine($"Build host:  {info.Host}");
            sb.AppendLine($"Compiler:    {info.CompilerDetail}");
            sb.AppendLine($"OpenCL:      {info.OpenClDetail}");

            if (info.Host == FluidX3dHostKind.Wsl)
            {
                sb.AppendLine();
                sb.AppendLine(
                    "This build runs inside WSL, which has no access to the GPU: the Nvidia WSL driver " +
                    "offers CUDA but no OpenCL device, so the run falls back to whatever CPU runtime the " +
                    "distro has. Installing a MinGW-w64 toolchain on Windows (w64devkit) switches the " +
                    "engine to a native build that does use the GPU.");
            }

            if (!info.IsUsable)
                sb.AppendLine().AppendLine("FluidX3D cannot run until the items above are resolved.");

            return sb.ToString().TrimEnd();
        }

        // ---- shell plumbing -----------------------------------------------------

        /// <summary>Run a bash snippet in whichever shell builds FluidX3D on this machine.</summary>
        public static ProcessResult RunShell(
            FluidX3dHostKind host,
            string script,
            CancellationToken cancellation,
            int timeoutMs = Timeout.Infinite,
            IProgressSink progress = null)
        {
            switch (host)
            {
                case FluidX3dHostKind.Wsl:
                    return ProcessRunner.Run(
                        "wsl",
                        "bash -lc " + OpenFoamPathTranslator.BashQuote(script),
                        null, progress, cancellation, timeoutMs);

                case FluidX3dHostKind.NativeUnix:
                    return ProcessRunner.Run(
                        "/bin/bash",
                        "-lc " + OpenFoamPathTranslator.BashQuote(script),
                        null, progress, cancellation, timeoutMs);

                case FluidX3dHostKind.NativeWindows:
                    // /s makes cmd strip exactly the outer pair of quotes and take the rest
                    // verbatim, which is the only quoting rule here that survives paths with
                    // spaces in them.
                    return ProcessRunner.Run(
                        "cmd.exe",
                        "/s /c \"" + script + "\"",
                        null, progress, cancellation, timeoutMs);

                default:
                    return new ProcessResult
                    {
                        ExitCode = 1,
                        StandardError = "No build environment is available for FluidX3D.",
                    };
            }
        }

        /// <summary>A Windows path as the build shell sees it.</summary>
        public static string ToShellPath(FluidX3dHostKind host, string windowsPath)
        {
            if (string.IsNullOrWhiteSpace(windowsPath))
                return windowsPath;

            if (host == FluidX3dHostKind.NativeWindows)
                return windowsPath;

            return host == FluidX3dHostKind.Wsl
                ? OpenFoamPathTranslator.ToWsl(windowsPath)
                : windowsPath.Replace('\\', '/');
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            foreach (var line in text.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0) return trimmed;
            }
            return null;
        }
    }
}
