using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using AeroGH.Core;

namespace AeroGH.Engines.Common
{
    /// <summary>What a child process left behind.</summary>
    internal sealed class ProcessResult
    {
        public int ExitCode { get; set; }
        public string StandardOutput { get; set; } = string.Empty;
        public string StandardError { get; set; } = string.Empty;
        public bool Cancelled { get; set; }
        public bool TimedOut { get; set; }

        public string CombinedLog
        {
            get
            {
                var sb = new StringBuilder();
                if (!string.IsNullOrEmpty(StandardOutput)) sb.AppendLine(StandardOutput);
                if (!string.IsNullOrEmpty(StandardError)) sb.AppendLine(StandardError);
                return sb.ToString();
            }
        }

        /// <summary>The last <paramref name="lines"/> non-blank lines, for an error message.</summary>
        public string Tail(int lines = 24)
        {
            var text = CombinedLog;
            if (string.IsNullOrWhiteSpace(text))
                return "The process produced no output.";

            var all = text.Replace("\r\n", "\n").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var start = Math.Max(0, all.Length - lines);
            return string.Join("\n", all, start, all.Length - start);
        }
    }

    /// <summary>
    /// Runs a child process with its output streamed line by line, and kills it on
    /// cancellation. Every engine here lives behind a process boundary, so this is the one
    /// piece of machinery all of them need.
    /// </summary>
    internal static class ProcessRunner
    {
        public static ProcessResult Run(
            string fileName,
            string arguments,
            string workingDirectory,
            IProgressSink progress,
            CancellationToken cancellation,
            int timeoutMs = Timeout.Infinite,
            IDictionary<string, string> environment = null)
        {
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

            const int DrainTimeoutMs = 5000;

            using (var process = new Process())
            {
                var startInfo = new ProcessStartInfo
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

                if (!string.IsNullOrWhiteSpace(workingDirectory))
                    startInfo.WorkingDirectory = workingDirectory;

                // ProcessStartInfo.Environment is already a copy of the parent. Overlay the
                // caller's keys so a toolchain can put its own bin directory on PATH without
                // mutating the Rhino process.
                if (environment != null)
                {
                    foreach (var pair in environment)
                    {
                        if (string.IsNullOrEmpty(pair.Key)) continue;
                        startInfo.Environment[pair.Key] = pair.Value ?? string.Empty;
                    }
                }

                process.StartInfo = startInfo;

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

                var timedOut = false;
                using (cancellation.Register(() => Kill(process)))
                {
                    if (timeoutMs == Timeout.Infinite)
                    {
                        process.WaitForExit();
                    }
                    else if (!process.WaitForExit(timeoutMs))
                    {
                        timedOut = true;
                        Kill(process);
                    }
                }

                // The parameterless overload is what flushes the async output readers, but it
                // only returns once the redirected pipes close. A killed wsl.exe leaves the
                // distro's relay holding them, so waiting without a bound is how a probe that
                // already timed out goes on to hang Grasshopper for as long as it is left
                // open, with no message on the capsule. Losing the last few lines of a log is
                // the cheaper failure.
                if (!process.WaitForExit(DrainTimeoutMs))
                    Kill(process);

                return new ProcessResult
                {
                    ExitCode = process.HasExited ? process.ExitCode : -1,
                    StandardOutput = stdout.ToString(),
                    StandardError = stderr.ToString(),
                    Cancelled = cancellation.IsCancellationRequested && process.HasExited,
                    TimedOut = timedOut,
                };
            }
        }

        private static void Kill(Process process)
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
