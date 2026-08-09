using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AeroGH.Core
{
    /// <summary>A human-readable diagnosis of an engine failure.</summary>
    public sealed class AeroError
    {
        public string Summary { get; set; }
        public string Detail { get; set; }
        public List<string> Suggestions { get; } = new List<string>();

        public override string ToString()
        {
            var s = Summary ?? "Unknown error";
            if (Suggestions.Count > 0)
                s += "\nTry: " + string.Join("; ", Suggestions);

            // The detail is the engine's own words. Without it a failure reads as
            // "something went wrong" and there is nothing to act on.
            var detail = CondenseDetail(Detail);
            if (!string.IsNullOrWhiteSpace(detail))
                s += "\nEngine said:\n" + detail;

            return s;
        }

        /// <summary>
        /// Keeps the lines a user can act on (the FOAM error banner and the lines under it)
        /// and drops the boilerplate header the solver prints on every run.
        /// </summary>
        private static string CondenseDetail(string detail, int maxLines = 10)
        {
            if (string.IsNullOrWhiteSpace(detail))
                return string.Empty;

            var lines = detail.Replace("\r\n", "\n").Split('\n')
                .Select(l => l.TrimEnd())
                .Where(l => l.Length > 0)
                .ToList();

            var banner = lines.FindIndex(l =>
                l.IndexOf("FOAM FATAL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("FOAM Warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                l.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0);

            if (banner >= 0)
                lines = lines.Skip(banner).Take(maxLines).ToList();
            else if (lines.Count > maxLines)
                lines = lines.Skip(lines.Count - maxLines).ToList();

            return string.Join("\n", lines.Select(l => "  " + l.Trim()));
        }
    }

    /// <summary>
    /// Translates raw engine logs/exceptions into actionable, plain-language guidance
    /// (never a raw OpenFOAM stack trace). This is the single funnel every engine call
    /// should pass failures through, per the design's "graceful errors" pillar.
    /// </summary>
    public static class AeroDiagnostics
    {
        private sealed class Rule
        {
            public Regex Pattern;
            public string Summary;
            public string[] Suggestions;
        }

        // Ordered most-specific first. Patterns are intentionally forgiving.
        private static readonly List<Rule> Rules = new List<Rule>
        {
            new Rule
            {
                Pattern = new Regex(@"snappyHexMesh.*(failed|cannot)", RegexOptions.IgnoreCase),
                Summary = "Meshing failed (snappyHexMesh).",
                Suggestions = new[]
                {
                    "Try a coarser quality preset or larger base cell size.",
                    "Check the geometry is closed/valid near the failing region.",
                    "Add a refinement region around thin features (need 2-3 cells per setback).",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"cannot find file.*points.*polyMesh", RegexOptions.IgnoreCase),
                Summary = "Mesh is missing or was not written.",
                Suggestions = new[] { "Re-run Auto Mesh before solving; the polyMesh folder is empty." },
            },
            new Rule
            {
                Pattern = new Regex(@"cannot satisfy memory|std::bad_alloc|out of memory", RegexOptions.IgnoreCase),
                Summary = "Ran out of memory.",
                Suggestions = new[]
                {
                    "Reduce cell count (coarser mesh or smaller domain).",
                    "Lower refinement levels.",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"floating point exception|diverg|nan|inf\b", RegexOptions.IgnoreCase),
                Summary = "Solution diverged (non-physical values).",
                Suggestions = new[]
                {
                    "Use the 'robust' scheme preset and lower relaxation factors.",
                    "Check inlet/outlet boundary assignments are correct.",
                    "Reduce the time step / Courant number for transient runs.",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"geometry too far from origin|far from origin", RegexOptions.IgnoreCase),
                Summary = "Geometry is too far from the world origin.",
                Suggestions = new[] { "Move the model near the origin before building the domain (use Terrain Domain to re-base)." },
            },
            new Rule
            {
                Pattern = new Regex(@"dimensionSet|expected a \[", RegexOptions.IgnoreCase),
                Summary = "A field file has malformed dimensions.",
                Suggestions = new[]
                {
                    "OpenFOAM dimensions must use square brackets, e.g. [0 1 -1 0 0 0 0].",
                    "Re-run the solver component so the case is rewritten.",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"cannot find patchfield entry|does not have.*boundaryfield|unable to find .*patch|patch fields.*(missing|not defined)", RegexOptions.IgnoreCase),
                Summary = "A 0/ field is missing an entry for a mesh patch.",
                Suggestions = new[]
                {
                    "Every patch in constant/polyMesh/boundary needs a boundaryField entry.",
                    "Re-run Auto Mesh and the solver together so the mesh and fields match.",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"keyword \w+ is undefined|undefined keyword|unknown \w*(model|type)\b", RegexOptions.IgnoreCase),
                Summary = "OpenFOAM rejected an entry in a case dictionary.",
                Suggestions = new[]
                {
                    "This usually means the case was written for a different OpenFOAM version.",
                    "Check the engine version reported by Install Engines.",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"command not found|is not recognized as an internal|not recognized as the name", RegexOptions.IgnoreCase),
                Summary = "The CFD engine was not found.",
                Suggestions = new[] { "Run the Install Engines component, or verify your WSL/blueCFD-Core installation." },
            },
            new Rule
            {
                // Word-boundary on mpi: the bare substring also matches "compilation", which
                // is how a FluidX3D g++ failure was reported as an MPI problem.
                Pattern = new Regex(@"\bmpi\b|dll.*mismatch|\blibmpi\b", RegexOptions.IgnoreCase),
                Summary = "Parallel (MPI) run failed.",
                Suggestions = new[] { "Set cores to 1 to run serially, or reinstall the matching MPI runtime." },
            },
            new Rule
            {
                Pattern = new Regex(@"cannot execute ['`]?as['`]?|collect2:|ld:.*cannot find|g\+\+.*fatal error", RegexOptions.IgnoreCase),
                Summary = "The FluidX3D C++ build failed.",
                Suggestions = new[]
                {
                    "Confirm Install Engines sees a MinGW/MSYS2 g++ with its bin directory intact (as.exe next to g++.exe).",
                    "On Windows, AeroGH prepends the compiler's folder to PATH for the build; a broken toolchain install still fails here.",
                },
            },
            new Rule
            {
                Pattern = new Regex(@"FOAM FATAL IO ERROR", RegexOptions.IgnoreCase),
                Summary = "OpenFOAM could not read a case dictionary.",
                Suggestions = new[] { "Check the file and line reported below." },
            },
            new Rule
            {
                Pattern = new Regex(@"FOAM FATAL ERROR", RegexOptions.IgnoreCase),
                Summary = "OpenFOAM stopped with a fatal error.",
                Suggestions = new[] { "Check the message below for the failing step." },
            },
        };

        /// <summary>Diagnose an engine log/output string.</summary>
        public static AeroError Translate(string engineOutput, SolverEngine engine = SolverEngine.OpenFoam)
        {
            var text = engineOutput ?? string.Empty;
            foreach (var rule in Rules)
            {
                if (rule.Pattern.IsMatch(text))
                {
                    var err = new AeroError { Summary = rule.Summary, Detail = Tail(text) };
                    err.Suggestions.AddRange(rule.Suggestions);
                    return err;
                }
            }

            // No rule matched. Lead with the first line of what actually happened rather
            // than a generic banner; AeroGH's own exceptions already say something useful.
            var firstLine = text
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))
                ?.Trim();

            return new AeroError
            {
                Summary = string.IsNullOrWhiteSpace(firstLine)
                    ? $"The {engine} engine reported an error."
                    : firstLine,
                Detail = Tail(text),
            };
        }

        /// <summary>Diagnose an exception (wraps message + any inner detail).</summary>
        public static AeroError Translate(Exception ex, SolverEngine engine = SolverEngine.OpenFoam)
        {
            if (ex == null)
                return new AeroError { Summary = "Unknown error." };

            var text = ex.Message ?? string.Empty;
            for (var inner = ex.InnerException; inner != null; inner = inner.InnerException)
                text += "\n" + inner.Message;

            // Deliberately the message, not ex.ToString(): a managed stack trace tells the
            // user nothing, while the engine log carried in the message tells them everything.
            var err = Translate(text, engine);
            err.Detail = text;
            return err;
        }

        private static string Tail(string text, int maxLines = 12)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var lines = text.Replace("\r\n", "\n").Split('\n');
            return string.Join("\n", lines.Reverse().Take(maxLines).Reverse());
        }
    }
}
