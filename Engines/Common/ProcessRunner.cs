using System;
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
            int timeoutMs = Timeout.Infinite)
        {
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();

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

                process.WaitForExit();

                return new ProcessResult
                {
                    ExitCode = process.ExitCode,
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
