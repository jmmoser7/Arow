using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AeroGH.Engines
{
    /// <summary>Translates paths between Windows and WSL mount notation.</summary>
    internal static class OpenFoamPathTranslator
    {
        private static readonly Regex WslPath = new Regex(
            @"^/mnt/(?<drive>[a-zA-Z])(?<rest>/.*)?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>Convert a Windows path to a WSL bash path (e.g. C:\case -> /mnt/c/case).</summary>
        public static string ToWsl(string windowsPath)
        {
            if (string.IsNullOrWhiteSpace(windowsPath))
                return windowsPath;

            var full = Path.GetFullPath(windowsPath);
            if (full.Length >= 2 && full[1] == ':')
            {
                var drive = char.ToLowerInvariant(full[0]);
                var rest = full.Substring(2).Replace('\\', '/');
                return $"/mnt/{drive}{rest}";
            }

            return full.Replace('\\', '/');
        }

        /// <summary>Convert a WSL path back to Windows when possible.</summary>
        public static string FromWsl(string wslPath)
        {
            if (string.IsNullOrWhiteSpace(wslPath))
                return wslPath;

            var m = WslPath.Match(wslPath.Replace('\\', '/'));
            if (!m.Success)
                return wslPath;

            var drive = char.ToUpperInvariant(m.Groups["drive"].Value[0]);
            var rest = m.Groups["rest"].Success ? m.Groups["rest"].Value : string.Empty;
            return drive + ":" + rest.Replace('/', Path.DirectorySeparatorChar);
        }

        /// <summary>Quote a path for bash -lc (handles spaces).</summary>
        public static string BashQuote(string path)
        {
            if (path == null) return "''";
            return "'" + path.Replace("'", "'\\''") + "'";
        }

        /// <summary>Escape a string for embedding inside double quotes in cmd.exe.</summary>
        public static string CmdEscape(string text)
        {
            if (text == null) return string.Empty;
            return text.Replace("\"", "\\\"");
        }
    }

    internal static class OpenFoamDefaults
    {
        public const double AirKinematicViscosity = 1.5e-5;
        public const string DefaultProjectRoot = "AeroGH";
        public const string GeometryStlName = "geometry.stl";
        public const string GeometrySurfaceName = "geometry";
    }

    internal sealed class OpenFoamRunResult
    {
        public int ExitCode { get; set; }
        public string StandardOutput { get; set; } = string.Empty;
        public string StandardError { get; set; } = string.Empty;
        public bool Cancelled { get; set; }

        public string CombinedLog
        {
            get
            {
                var sb = new StringBuilder();
                if (!string.IsNullOrEmpty(StandardOutput))
                    sb.AppendLine(StandardOutput);
                if (!string.IsNullOrEmpty(StandardError))
                    sb.AppendLine(StandardError);
                return sb.ToString();
            }
        }

        public void ThrowIfFailed(string commandLabel)
        {
            if (Cancelled)
                throw new OperationCanceledException($"{commandLabel} was cancelled.");

            if (ExitCode == 0)
                return;

            var log = CombinedLog;
            throw new InvalidOperationException(
                $"OpenFOAM command '{commandLabel}' failed (exit {ExitCode}).\n{Tail(log)}");
        }

        private static string Tail(string text, int maxLines = 24)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length <= maxLines) return text;
            return string.Join("\n", lines, lines.Length - maxLines, maxLines);
        }
    }

    internal enum OpenFoamBackendKind
    {
        None = 0,
        Wsl = 1,
        BlueCfd = 2,
    }

    internal sealed class OpenFoamRuntimeInfo
    {
        public OpenFoamBackendKind Backend { get; set; }
        public string Detail { get; set; }
        public string BashPath { get; set; }
        public string OpenFoamBashrc { get; set; }
        public string BlueCfdRoot { get; set; }
        public string BlueCfdBat { get; set; }
        /// <summary>Detected OpenFOAM major version (e.g. 12), or 0 if unknown.</summary>
        public int OpenFoamMajorVersion { get; set; }
        /// <summary>When true, run via cmd.exe + setvars_OF*.bat (blueCFD-Core 2024+).</summary>
        public bool PreferSetvarsCmd { get; set; }

        /// <summary>
        /// Absolute path to mpirun for the blueCFD track, where setvars does not put MS-MPI
        /// on PATH. Null when no MPI launcher was found, which forces serial solves.
        /// </summary>
        public string MpiRunPath { get; set; }

        /// <summary>
        /// Directory holding the MPI build of libPstream. blueCFD-Core 2024 ships it as
        /// <c>MS-MPI-10.1.2</c> but its setvars script puts <c>MS-MPI-10.1</c> on PATH, so the
        /// dummy (serial-only) build wins and any parallel run aborts. Prepending the real
        /// directory is what makes MPI usable.
        /// </summary>
        public string MpiLibDirectory { get; set; }
    }
}
