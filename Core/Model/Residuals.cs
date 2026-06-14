using System.Collections.Generic;
using System.Linq;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// Convergence history streamed from a running/finished solve. Each field name maps
    /// to its residual series over iterations/time. The convergence inspector turns this
    /// into a plain-language verdict.
    /// </summary>
    public sealed class Residuals
    {
        /// <summary>Residual series per field (e.g. "Ux", "Uy", "p", "k", "omega").</summary>
        public Dictionary<string, List<double>> Series { get; } = new Dictionary<string, List<double>>();

        /// <summary>Iteration (or time-step) count covered by the series.</summary>
        public int Iterations { get; set; }

        public ConvergenceVerdict Verdict { get; set; } = ConvergenceVerdict.Unknown;

        /// <summary>Human-readable convergence explanation.</summary>
        public string Message { get; set; }

        public void Append(string field, double value)
        {
            if (!Series.TryGetValue(field, out var list))
            {
                list = new List<double>();
                Series[field] = list;
            }
            list.Add(value);
        }

        /// <summary>The latest residual recorded for a field, or null if none.</summary>
        public double? Latest(string field)
            => Series.TryGetValue(field, out var list) && list.Count > 0 ? list[list.Count - 1] : (double?)null;

        /// <summary>The worst (largest) latest residual across all fields.</summary>
        public double? WorstLatest()
        {
            var latest = Series.Values
                .Where(l => l.Count > 0)
                .Select(l => l[l.Count - 1])
                .ToList();
            return latest.Count > 0 ? latest.Max() : (double?)null;
        }

        public override string ToString()
            => $"Residuals({Series.Count} fields, {Iterations} iters, {Verdict})";
    }
}
