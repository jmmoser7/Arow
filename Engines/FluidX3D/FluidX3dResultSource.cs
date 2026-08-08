using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AeroGH.Core;
using AeroGH.Core.Model;
using Rhino.Geometry;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// What FluidX3D calls each quantity.
    ///
    /// The gap worth naming is pressure: a lattice-Boltzmann code has no pressure field. It
    /// carries density, and pressure is an equation of state away - which makes it a derived
    /// number whose accuracy is bounded by the density fluctuations the method allows, not a
    /// measured one. It is reported as kinematic pressure so it is the same quantity the
    /// OpenFOAM path returns and the two can be compared.
    /// </summary>
    internal sealed class FluidX3dFieldVocabulary : IFieldVocabulary
    {
        public static readonly FluidX3dFieldVocabulary Instance = new FluidX3dFieldVocabulary();

        private static readonly Dictionary<CanonicalField, FieldBinding> Bindings =
            new Dictionary<CanonicalField, FieldBinding>
            {
                [CanonicalField.Velocity] = new FieldBinding
                {
                    Canonical = CanonicalField.Velocity,
                    EngineFieldName = "u",
                    IsVector = true,
                },
                [CanonicalField.Density] = new FieldBinding
                {
                    Canonical = CanonicalField.Density,
                    EngineFieldName = "rho",
                },
                [CanonicalField.PressureGauge] = new FieldBinding
                {
                    Canonical = CanonicalField.PressureGauge,
                    EngineFieldName = "rho",
                    DerivationNote =
                        "derived from density through the lattice equation of state and reported as kinematic " +
                        "pressure in m^2/s^2, so it matches what the OpenFOAM path returns",
                },
                [CanonicalField.Temperature] = new FieldBinding
                {
                    Canonical = CanonicalField.Temperature,
                    EngineFieldName = "T",
                },
            };

        public IEnumerable<CanonicalField> Supported => Bindings.Keys;

        public bool TryResolve(CanonicalField field, out FieldBinding binding)
            => Bindings.TryGetValue(field, out binding);

        public bool TryInterpret(string engineFieldName, out CanonicalField canonical)
        {
            canonical = CanonicalField.Velocity;
            if (string.IsNullOrWhiteSpace(engineFieldName)) return false;

            switch (engineFieldName.Trim().ToUpperInvariant())
            {
                case "U": canonical = CanonicalField.Velocity; return true;
                case "P": canonical = CanonicalField.PressureGauge; return true;
                case "RHO": canonical = CanonicalField.Density; return true;
                case "T": canonical = CanonicalField.Temperature; return true;
                default: return false;
            }
        }
    }

    /// <summary>
    /// Reads fields back out of a finished FluidX3D run.
    ///
    /// The engine leaves a series of whole-domain snapshots, and turning those into an
    /// answer means deciding which ones count. For a transient study that is one frame. For
    /// the steady-equivalent path it is the mean of every frame after the start-up has
    /// washed out - and that mean is a different quantity from what a steady solver
    /// converges to, so it is labelled as one rather than quietly substituted.
    /// </summary>
    internal sealed class FluidX3dResultSource : IResultSource
    {
        /// <summary>Ceiling on how many points are returned when the caller names none.</summary>
        private const int MaxImplicitSamples = 250_000;

        public IFieldVocabulary Vocabulary => FluidX3dFieldVocabulary.Instance;

        public FieldResult Read(CaseHandle caseHandle, FieldReadRequest request)
        {
            if (caseHandle == null) throw new ArgumentNullException(nameof(caseHandle));
            if (request == null) throw new ArgumentNullException(nameof(request));

            var metadata = FluidX3dCaseMetadata.Load(caseHandle.Directory)
                ?? throw new InvalidOperationException(
                    $"{caseHandle.Directory} does not hold a FluidX3D case: its metadata file is missing. " +
                    "Re-run the simulation to regenerate it.");

            var binding = ResolveBinding(request);
            var snapshots = SelectSnapshots(caseHandle.Directory, binding.EngineFieldName, metadata, request);

            if (snapshots.Count == 0)
            {
                throw new InvalidOperationException(
                    $"The run left no {binding.EngineFieldName} snapshots in {caseHandle.Directory}. " +
                    "Either it has not been solved yet, or the field was not among the requested outputs.");
            }

            var result = new FieldResult
            {
                FieldName = binding.EngineFieldName,
                Canonical = binding.Canonical,
                IsVector = binding.IsVector,
                Source = caseHandle,
                Fidelity = FidelityTier.Preview,
            };

            var points = ResolveSamplePoints(request, metadata, result);
            Accumulate(snapshots, metadata, binding, points, result);

            DescribeWindow(snapshots, metadata, request, result);

            if (binding.DerivationNote != null)
                result.Warnings.Add($"{CanonicalFields.Label(binding.Canonical)}: {binding.DerivationNote}.");

            return result;
        }

        // ---- choosing what to read ---------------------------------------------

        private static FieldBinding ResolveBinding(FieldReadRequest request)
        {
            var vocabulary = FluidX3dFieldVocabulary.Instance;

            if (request.Canonical.HasValue)
            {
                if (vocabulary.TryResolve(request.Canonical.Value, out var binding))
                    return binding;

                throw new InvalidOperationException(
                    $"FluidX3D does not produce {CanonicalFields.Label(request.Canonical.Value)}. " +
                    "It solves the lattice-Boltzmann equation directly, so there are no turbulence-model " +
                    "fields to read; use the OpenFOAM engine for those.");
            }

            if (vocabulary.TryInterpret(request.EngineFieldName, out var canonical) &&
                vocabulary.TryResolve(canonical, out var named))
                return named;

            throw new InvalidOperationException(
                $"FluidX3D has no field called \"{request.EngineFieldName}\". It exports velocity, density " +
                "and, in a buoyant case, temperature.");
        }

        /// <summary>
        /// Which frames make up the answer: the nearest one for a moment in time, or every
        /// frame in the averaging window for a mean.
        /// </summary>
        private static List<FluidX3dSnapshot> SelectSnapshots(
            string caseDirectory,
            string fieldPrefix,
            FluidX3dCaseMetadata metadata,
            FieldReadRequest request)
        {
            var all = FluidX3dVtkReader.Discover(caseDirectory, fieldPrefix);
            if (all.Count == 0) return all;

            if (request.Averaging != FieldAveraging.TimeMean)
            {
                var target = request.Time;
                var chosen = target.HasValue
                    ? all.OrderBy(s => Math.Abs(metadata.TimeAt(s.Step) - target.Value)).First()
                    : all[all.Count - 1];

                return new List<FluidX3dSnapshot> { chosen };
            }

            var start = request.WindowStart ?? metadata.AveragingStart;
            var end = request.WindowEnd ?? double.MaxValue;

            var window = all.Where(s =>
            {
                var t = metadata.TimeAt(s.Step);
                return t >= start && t <= end;
            }).ToList();

            // An empty window means the run was too short for the washout fraction asked
            // for. Falling back to the last frame keeps a number flowing, and the caveat
            // travels with it.
            return window.Count > 0 ? window : new List<FluidX3dSnapshot> { all[all.Count - 1] };
        }

        /// <summary>
        /// Where to sample. With no points named, a uniform lattice would hand back one per
        /// cell, which for a domain of this kind is tens of millions of points and useless
        /// on a canvas, so a regular subsample is returned instead and said to be one.
        /// </summary>
        private static List<Point3d> ResolveSamplePoints(
            FieldReadRequest request, FluidX3dCaseMetadata metadata, FieldResult result)
        {
            if (request.SamplePoints != null && request.SamplePoints.Count > 0)
                return request.SamplePoints.ToList();

            var lattice = metadata.Lattice;
            var total = lattice.CellCount;
            var stride = Math.Max(1, (int)Math.Ceiling(Math.Pow((double)total / MaxImplicitSamples, 1.0 / 3.0)));

            var points = new List<Point3d>();
            for (var z = 0; z < lattice.Nz; z += stride)
                for (var y = 0; y < lattice.Ny; y += stride)
                    for (var x = 0; x < lattice.Nx; x += stride)
                        points.Add(lattice.CellCentre(x, y, z));

            if (stride > 1)
            {
                result.Warnings.Add(
                    $"No sample points were given, so every {stride}th cell in each direction is returned " +
                    $"({points.Count:N0} of {total:N0}). Supply points, a section plane or a probe grid to " +
                    "sample the lattice where it matters.");
            }

            return points;
        }

        // ---- reading -------------------------------------------------------------

        /// <summary>
        /// Sum every chosen frame at every sample point, then divide. Frames are opened one
        /// at a time and sampled in place: a snapshot of a large lattice does not fit in
        /// memory comfortably, and there may be dozens of them in an averaging window.
        /// </summary>
        private static void Accumulate(
            List<FluidX3dSnapshot> snapshots,
            FluidX3dCaseMetadata metadata,
            FieldBinding binding,
            List<Point3d> points,
            FieldResult result)
        {
            var lattice = metadata.Lattice;
            var sumScalar = new double[points.Count];
            var sumVector = new Vector3d[points.Count];
            var counted = 0;
            var outside = 0;

            var cellCoordinates = new double[points.Count * 3];
            for (var i = 0; i < points.Count; i++)
            {
                lattice.WorldToLattice(points[i], out var cx, out var cy, out var cz);
                cellCoordinates[i * 3] = cx;
                cellCoordinates[i * 3 + 1] = cy;
                cellCoordinates[i * 3 + 2] = cz;
            }

            foreach (var snapshot in snapshots)
            {
                var isFirstFrame = counted == 0;

                using (var frame = FluidX3dVtkFrame.Open(snapshot))
                {
                    var sample = new double[Math.Max(frame.Components, 3)];

                    for (var i = 0; i < points.Count; i++)
                    {
                        var ok = frame.TrySample(
                            cellCoordinates[i * 3], cellCoordinates[i * 3 + 1], cellCoordinates[i * 3 + 2], sample);

                        if (!ok)
                        {
                            // Counted once rather than once per frame: it is a property of
                            // where the points are, not of how many were averaged.
                            if (isFirstFrame) outside++;
                            continue;
                        }

                        if (frame.IsVector)
                        {
                            // The lattice components are along the domain frame, which is
                            // not the world frame for a wind-aligned tunnel.
                            sumVector[i] += lattice.LatticeToWorldVector(sample[0], sample[1], sample[2]);
                        }
                        else
                        {
                            sumScalar[i] += ToCanonical(sample[0], binding, metadata);
                        }
                    }
                }

                counted++;
            }

            var scale = counted > 0 ? 1.0 / counted : 1.0;
            var bounds = BoundingBox.Empty;

            for (var i = 0; i < points.Count; i++)
            {
                result.Points.Add(points[i]);
                bounds.Union(points[i]);

                if (binding.IsVector)
                {
                    var v = sumVector[i] * scale;
                    result.Vectors.Add(v);
                    result.Scalars.Add(v.Length);
                }
                else
                {
                    result.Scalars.Add(sumScalar[i] * scale);
                }
            }

            result.Bounds = bounds;

            if (outside > 0)
            {
                result.Warnings.Add(
                    $"{outside:N0} sample point(s) fell outside the lattice and were skipped.");
            }
        }

        /// <summary>
        /// Density to kinematic gauge pressure.
        ///
        /// The lattice equation of state is p = rho * c_s^2 with c_s^2 = 1/3 in lattice
        /// units, so in SI the sound speed is dx/dt over root three. Dividing out the
        /// reference density leaves m^2/s^2, matching the incompressible OpenFOAM convention.
        /// </summary>
        private static double ToCanonical(double raw, FieldBinding binding, FluidX3dCaseMetadata metadata)
        {
            if (binding.Canonical != CanonicalField.PressureGauge)
                return raw;

            var dx = metadata.Lattice?.Dx ?? 0.0;
            var dt = metadata.Dt;
            var referenceDensity = metadata.ReferenceDensity;

            if (dx <= 0 || dt <= 0 || referenceDensity <= 0) return 0.0;

            var speedOfSound = dx / dt;
            var soundSpeedSquared = speedOfSound * speedOfSound / 3.0;

            // FluidX3D exports density in SI, anchored so the undisturbed lattice density of
            // one maps onto the case's air density. The fluctuation about it is the signal.
            return (raw - referenceDensity) / referenceDensity * soundSpeedSquared;
        }

        private static void DescribeWindow(
            List<FluidX3dSnapshot> snapshots,
            FluidX3dCaseMetadata metadata,
            FieldReadRequest request,
            FieldResult result)
        {
            var first = metadata.TimeAt(snapshots[0].Step);
            var last = metadata.TimeAt(snapshots[snapshots.Count - 1].Step);

            result.Time = last;

            if (request.Averaging != FieldAveraging.TimeMean)
            {
                result.Averaging = FieldAveraging.Instantaneous;
                result.Warnings.Add(
                    "This is one moment of a turbulent flow, not a mean. Two frames from the same run will " +
                    "differ; ask for a time average to get a number worth comparing.");
                return;
            }

            result.Averaging = FieldAveraging.TimeMean;
            result.AveragingStart = first;
            result.AveragingEnd = last;

            if (snapshots.Count < 4)
            {
                result.Warnings.Add(
                    $"The average is over only {snapshots.Count} snapshot(s) between {first:0.#} and {last:0.#} s. " +
                    "That is too few to have averaged out the turbulence; lengthen the run or ask for more " +
                    "snapshots.");
            }
        }
    }
}
