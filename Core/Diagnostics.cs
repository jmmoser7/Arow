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
                s += " -> " + string.Join("; ", Suggestions);
            return s;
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
                Pattern = new Regex(@"command not found|is not recognized|no such file or directory.*(foam|wsl|blueCFD)", RegexOptions.IgnoreCase),
                Summary = "The CFD engine was not found.",
                Suggestions = new[] { "Run the Install Engines component, or verify your WSL/blueCFD-Core installation." },
            },
            new Rule
            {
                Pattern = new Regex(@"mpi|dll.*mismatch|libmpi", RegexOptions.IgnoreCase),
                Summary = "Parallel (MPI) run failed.",
                Suggestions = new[] { "Set cores to 1 to run serially, or reinstall the matching MPI runtime." },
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

            return new AeroError
            {
                Summary = $"The {engine} engine reported an error.",
                Detail = Tail(text),
            };
        }

        /// <summary>Diagnose an exception (wraps message + any inner detail).</summary>
        public static AeroError Translate(Exception ex, SolverEngine engine = SolverEngine.OpenFoam)
        {
            if (ex == null)
                return new AeroError { Summary = "Unknown error." };

            var byText = Translate(ex.Message, engine);
            byText.Detail = ex.ToString();
            return byText;
        }

        private static string Tail(string text, int maxLines = 12)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var lines = text.Replace("\r\n", "\n").Split('\n');
            return string.Join("\n", lines.Reverse().Take(maxLines).Reverse());
        }
    }
}
