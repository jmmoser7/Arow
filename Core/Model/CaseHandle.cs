using System;
using System.Collections.Generic;

namespace AeroGH.Core.Model
{
    /// <summary>
    /// Opaque reference to a solver case on disk. Flows from simulation components to
    /// results/visualization components. The actual fields are read lazily via
    /// <see cref="ISolverProvider.ReadField"/> using this handle.
    /// </summary>
    public sealed class CaseHandle
    {
        /// <summary>Root case directory (contains 0/, constant/, system/ for OpenFOAM).</summary>
        public string Directory { get; set; }

        /// <summary>Friendly case name (used in UI and sub-folder naming).</summary>
        public string Name { get; set; }

        public SolverEngine Engine { get; set; }

        public StudyType Study { get; set; }

        /// <summary>True once a solver has produced at least one writable time/result.</summary>
        public bool Solved { get; set; }

        public DateTime? LastRun { get; set; }

        /// <summary>Field names available to read back (e.g. "U", "p", "k", "T").</summary>
        public List<string> AvailableFields { get; } = new List<string>();

        /// <summary>Written time directories / iteration snapshots (sorted ascending).</summary>
        public List<double> Times { get; } = new List<double>();

        /// <summary>The most recently written time, or 0 if none.</summary>
        public double LatestTime => Times.Count > 0 ? Times[Times.Count - 1] : 0.0;

        public override string ToString()
            => $"CaseHandle({Name ?? "case"}, {Engine}, {(Solved ? Times.Count + " times" : "unsolved")})";
    }
}
