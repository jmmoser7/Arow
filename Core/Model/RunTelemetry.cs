using System.Collections.Generic;
using System.Linq;

namespace AeroGH.Core.Model
{
    /// <summary>What a convergence series is actually measuring.</summary>
    public enum TelemetryKind
    {
        /// <summary>Equation residuals from an iterative steady solve. Smaller is better.</summary>
        Residual = 0,
        /// <summary>
        /// Drift of a monitored quantity's rolling mean in a transient solve. A
        /// lattice-Boltzmann run never "converges"; it becomes statistically stationary,
        /// and this measures how far it still is from that.
        /// </summary>
        Stationarity = 1,
    }

    /// <summary>
    /// How a run is progressing towards an answer, in whatever terms its engine measures
    /// that. A RANS solve drops residuals; a transient solve settles into a stationary
    /// state. Both are "is it done yet", and both drive the same inspector, but calling a
    /// stationarity drift a residual would invite people to read a convergence criterion
    /// into a number that does not have one.
    /// </summary>
    public sealed class RunTelemetry
    {
        public TelemetryKind Kind { get; set; } = TelemetryKind.Residual;

        /// <summary>What the series measures, for axis labels and messages.</summary>
        public string MetricLabel { get; set; } = "residual";

        /// <summary>One series per monitored quantity, in step order.</summary>
        public Dictionary<string, List<double>> Series { get; } = new Dictionary<string, List<double>>();

        /// <summary>Iterations for a steady solve, time steps for a transient one.</summary>
        public int Steps { get; set; }

        /// <summary>Physical seconds covered, when the run is time-accurate.</summary>
        public double? PhysicalTime { get; set; }

        public ConvergenceVerdict Verdict { get; set; } = ConvergenceVerdict.Unknown;

        /// <summary>Plain-language explanation of the verdict.</summary>
        public string Message { get; set; }

        public void Append(string metric, double value)
        {
            if (!Series.TryGetValue(metric, out var list))
            {
                list = new List<double>();
                Series[metric] = list;
            }
            list.Add(value);
        }

        public double? Latest(string metric)
            => Series.TryGetValue(metric, out var list) && list.Count > 0 ? list[list.Count - 1] : (double?)null;

        /// <summary>The worst (largest) latest value across all series.</summary>
        public double? WorstLatest()
        {
            var latest = Series.Values.Where(l => l.Count > 0).Select(l => l[l.Count - 1]).ToList();
            return latest.Count > 0 ? latest.Max() : (double?)null;
        }

        /// <summary>
        /// The residual-shaped view the Convergence Inspector and <c>Param_Residuals</c>
        /// consume, so a transient engine's telemetry still plots without either side
        /// pretending it is something it is not.
        /// </summary>
        public Residuals AsResiduals()
        {
            var residuals = new Residuals
            {
                Iterations = Steps,
                Verdict = Verdict,
                Message = Message,
            };
            foreach (var kv in Series)
                residuals.Series[kv.Key] = new List<double>(kv.Value);
            return residuals;
        }

        public static RunTelemetry FromResiduals(Residuals residuals)
        {
            var telemetry = new RunTelemetry
            {
                Kind = TelemetryKind.Residual,
                MetricLabel = "residual",
                Steps = residuals?.Iterations ?? 0,
                Verdict = residuals?.Verdict ?? ConvergenceVerdict.Unknown,
                Message = residuals?.Message,
            };

            if (residuals != null)
            {
                foreach (var kv in residuals.Series)
                    telemetry.Series[kv.Key] = new List<double>(kv.Value);
            }

            return telemetry;
        }

        public override string ToString()
            => $"RunTelemetry({Kind}, {Series.Count} series, {Steps} steps, {Verdict})";
    }
}
