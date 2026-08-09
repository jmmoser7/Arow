using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using AeroGH.Core;
using AeroGH.Engines.Common;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Compiles a generated case into its own binary.
    ///
    /// FluidX3D builds one executable per setup, from a fixed pair of filenames inside its
    /// source tree, and its build script launches whatever it just linked. Neither fits a
    /// tool that runs many cases from many definitions, so the tree is borrowed for the
    /// length of a compile - originals saved, generated sources dropped in, originals put
    /// back - and the resulting binary is moved into the case folder, where it runs with
    /// its own geometry and its own export directory.
    ///
    /// Borrowing the tree is serialized process-wide. Two Grasshopper solves compiling into
    /// the same checkout at once would each see the other's setup.cpp.
    /// </summary>
    internal static class FluidX3dBuilder
    {
        public const string BinaryName = "FluidX3D";

        /// <summary>Windows will not launch a program that is not named like one.</summary>
        public const string WindowsBinaryName = "FluidX3D.exe";

        public static string BinaryNameFor(FluidX3dHostKind host)
            => host == FluidX3dHostKind.NativeWindows ? WindowsBinaryName : BinaryName;

        /// <summary>Records which sources the case binary was built from.</summary>
        private const string StampName = "aerogh-build.stamp";

        private const string BackupSuffix = ".aerogh-backup";

        private static readonly object TreeGate = new object();

        /// <summary>
        /// Ensure the case directory holds a binary built from its current sources, and
        /// return its path. Returns immediately when the last build already matches.
        /// </summary>
        public static string Build(
            FluidX3dRuntimeInfo runtime,
            string caseDirectory,
            string fingerprint,
            IProgressSink progress,
            CancellationToken cancellation)
        {
            if (runtime == null || !runtime.IsUsable)
                throw new InvalidOperationException(runtime?.Detail ?? "FluidX3D is not configured.");

            var binaryPath = Path.Combine(caseDirectory, BinaryNameFor(runtime.Host));

            if (IsUpToDate(caseDirectory, binaryPath, fingerprint))
            {
                progress?.Report(0.35, "Reusing the binary from the last build (sources unchanged).");
                return binaryPath;
            }

            lock (TreeGate)
            {
                var setupPath = Path.Combine(runtime.SourceRoot, "src", FluidX3dSetupEmitter.SetupFileName);
                var definesPath = Path.Combine(runtime.SourceRoot, "src", FluidX3dSetupEmitter.DefinesFileName);

                // A previous session that died mid-build leaves its generated sources in the
                // tree. Putting the originals back before touching anything means a crash
                // costs one build, not the user's checkout.
                RestoreIfPresent(setupPath);
                RestoreIfPresent(definesPath);

                Backup(setupPath);
                Backup(definesPath);

                try
                {
                    File.Copy(Path.Combine(caseDirectory, FluidX3dSetupEmitter.SetupFileName), setupPath, true);
                    File.Copy(Path.Combine(caseDirectory, FluidX3dSetupEmitter.DefinesFileName), definesPath, true);

                    Compile(runtime, progress, cancellation);
                    CollectBinary(runtime, binaryPath);
                }
                finally
                {
                    RestoreIfPresent(setupPath);
                    RestoreIfPresent(definesPath);
                }
            }

            MakeExecutable(runtime, binaryPath, cancellation);
            File.WriteAllText(Path.Combine(caseDirectory, StampName), fingerprint ?? string.Empty);

            return binaryPath;
        }

        // ---- the compile itself -------------------------------------------------

        private static void Compile(
            FluidX3dRuntimeInfo runtime, IProgressSink progress, CancellationToken cancellation)
        {
            progress?.Report(0.2, "Compiling FluidX3D for this case...");

            var sink = new CompileProgressSink(progress);

            var result = runtime.Host == FluidX3dHostKind.NativeWindows
                ? CompileNatively(runtime, sink, cancellation)
                : CompileWithMakeScript(runtime, sink, cancellation);

            if (result.Cancelled || cancellation.IsCancellationRequested)
                throw new OperationCanceledException(cancellation);

            if (result.TimedOut)
            {
                throw new InvalidOperationException(
                    "The FluidX3D build did not finish within twenty minutes. Check that the compiler is not " +
                    "waiting on something, and that the OpenCL headers in the source tree are complete.");
            }

            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "Compiling the generated FluidX3D case failed.\n\n" + result.Tail(30));
            }
        }

        private static ProcessResult CompileWithMakeScript(
            FluidX3dRuntimeInfo runtime, IProgressSink sink, CancellationToken cancellation)
        {
            var script =
                "cd " + OpenFoamPathTranslator.BashQuote(runtime.ShellSourceRoot) + " && " +
                "AEROGH_COMPILE_ONLY=1 bash make.sh";

            return FluidX3dToolchain.RunShell(
                runtime.Host, script, cancellation, timeoutMs: 20 * 60 * 1000, progress: sink);
        }

        /// <summary>
        /// Compile on the Windows side, where the GPU is.
        ///
        /// make.sh is not used here, and not only because there is no shell to run it in: it
        /// ends by launching whatever it just linked, which is exactly what the generated
        /// setup guards against with an environment variable. Issuing the compiler command
        /// directly drops both problems. The command itself is the one upstream falls back to
        /// when make is unavailable, with a .exe on the output and the import library that
        /// already ships in the checkout for linking against the Windows OpenCL loader.
        /// </summary>
        private static ProcessResult CompileNatively(
            FluidX3dRuntimeInfo runtime, IProgressSink sink, CancellationToken cancellation)
        {
            var sourceDirectory = Path.Combine(runtime.SourceRoot, "src");
            var sources = Directory.GetFiles(sourceDirectory, "*.cpp");

            if (sources.Length == 0)
            {
                throw new InvalidOperationException(
                    $"{sourceDirectory} holds no C++ sources, so there is nothing to compile. " +
                    "Check that the configured path is a complete FluidX3D checkout.");
            }

            Array.Sort(sources, StringComparer.OrdinalIgnoreCase);

            var binDirectory = Path.Combine(runtime.SourceRoot, "bin");
            Directory.CreateDirectory(binDirectory);

            var arguments = new StringBuilder();
            foreach (var source in sources)
                arguments.Append(Quote(source)).Append(' ');

            arguments
                .Append("-o ").Append(Quote(Path.Combine(binDirectory, WindowsBinaryName))).Append(' ')
                .Append("-std=c++17 -pthread -O -Wno-comment ")
                .Append("-I").Append(Quote(Path.Combine(sourceDirectory, "OpenCL", "include"))).Append(' ')
                .Append("-L").Append(Quote(Path.Combine(sourceDirectory, "OpenCL", "lib"))).Append(' ')
                .Append("-lOpenCL");

            // w64devkit and MSYS2 ship as/ld next to g++. Rhino's PATH rarely includes that
            // folder, so g++ finds itself by absolute path then fails looking up `as`. Put the
            // compiler's directory first on PATH for this process only.
            var compilerDirectory = Path.GetDirectoryName(runtime.CompilerPath);
            var path = string.IsNullOrEmpty(compilerDirectory)
                ? Environment.GetEnvironmentVariable("PATH")
                : compilerDirectory + Path.PathSeparator +
                  (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);

            return ProcessRunner.Run(
                runtime.CompilerPath,
                arguments.ToString(),
                runtime.SourceRoot,
                sink,
                cancellation,
                timeoutMs: 20 * 60 * 1000,
                environment: new Dictionary<string, string> { ["PATH"] = path });
        }

        private static string Quote(string path) => "\"" + path + "\"";

        /// <summary>
        /// Move the freshly linked binary out of the shared tree and into the case, so the
        /// next case's build cannot overwrite it and so it runs beside its own geometry.
        /// </summary>
        private static void CollectBinary(FluidX3dRuntimeInfo runtime, string binaryPath)
        {
            var built = Path.Combine(runtime.SourceRoot, "bin", BinaryNameFor(runtime.Host));
            if (!File.Exists(built))
            {
                throw new InvalidOperationException(
                    $"The build reported success but produced no binary at {built}. " +
                    "Check the compile output above for a linker error.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(binaryPath) ?? ".");
            File.Copy(built, binaryPath, true);
        }

        /// <summary>
        /// The executable bit does not survive every route onto a Windows filesystem, and
        /// its absence surfaces as a bare "permission denied" at launch.
        /// </summary>
        private static void MakeExecutable(
            FluidX3dRuntimeInfo runtime, string binaryPath, CancellationToken cancellation)
        {
            // Windows has no executable bit to lose.
            if (runtime.Host == FluidX3dHostKind.NativeWindows)
                return;

            var shellPath = FluidX3dToolchain.ToShellPath(runtime.Host, binaryPath);
            FluidX3dToolchain.RunShell(
                runtime.Host,
                "chmod +x " + OpenFoamPathTranslator.BashQuote(shellPath),
                cancellation,
                timeoutMs: 30000);
        }

        // ---- build cache --------------------------------------------------------

        private static bool IsUpToDate(string caseDirectory, string binaryPath, string fingerprint)
        {
            if (string.IsNullOrEmpty(fingerprint) || !File.Exists(binaryPath))
                return false;

            var stampPath = Path.Combine(caseDirectory, StampName);
            if (!File.Exists(stampPath))
                return false;

            try
            {
                return string.Equals(File.ReadAllText(stampPath).Trim(), fingerprint, StringComparison.Ordinal);
            }
            catch (IOException)
            {
                return false;
            }
        }

        // ---- borrowing the source tree ------------------------------------------

        private static void Backup(string path)
        {
            if (File.Exists(path))
                File.Copy(path, path + BackupSuffix, true);
        }

        private static void RestoreIfPresent(string path)
        {
            var backup = path + BackupSuffix;
            if (!File.Exists(backup))
                return;

            try
            {
                File.Copy(backup, path, true);
                File.Delete(backup);
            }
            catch (IOException)
            {
                // Leaving the backup in place is the safe failure: the next build finds it
                // and tries again rather than treating the generated file as the original.
            }
        }

        /// <summary>
        /// Turns compiler chatter into a moving progress bar.
        ///
        /// There is no total to divide by - the build script does not say how many
        /// translation units it is about to work through - so the fraction approaches the
        /// end of its range without reaching it. That is honest about what is known, and it
        /// still distinguishes a build that is working from one that has hung.
        /// </summary>
        private sealed class CompileProgressSink : IProgressSink
        {
            private readonly IProgressSink _inner;
            private int _steps;

            public CompileProgressSink(IProgressSink inner)
            {
                _inner = inner;
            }

            public void Report(double fraction, string status) => _inner?.Report(fraction, status);

            public void Log(string line)
            {
                _inner?.Log(line);

                if (string.IsNullOrEmpty(line)) return;

                _steps++;
                var fraction = 0.2 + 0.6 * (1.0 - Math.Exp(-_steps / 25.0));
                _inner?.Report(fraction, "Compiling FluidX3D for this case...");
            }
        }
    }
}
