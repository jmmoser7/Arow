using System;
using System.Threading;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// Reads fields back out of a solved OpenFOAM case, resolving neutral quantity names
    /// through the OpenFOAM vocabulary so callers do not have to know that velocity is
    /// stored as "U".
    /// </summary>
    internal sealed class OpenFoamResultSource : IResultSource
    {
        private readonly OpenFoamRunner _runner;

        public OpenFoamResultSource(OpenFoamRunner runner)
        {
            _runner = runner;
        }

        public IFieldVocabulary Vocabulary => OpenFoamFieldVocabulary.Instance;

        public FieldResult Read(CaseHandle caseHandle, FieldReadRequest request)
        {
            if (caseHandle == null)
                throw new ArgumentNullException(nameof(caseHandle));
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            var binding = ResolveBinding(request);
            var fieldName = binding?.EngineFieldName ?? request.EngineFieldName;

            if (string.IsNullOrWhiteSpace(fieldName))
                throw new ArgumentException("No field was requested.", nameof(request));

            var result = OpenFoamFieldReader.ReadFieldFromCase(
                caseHandle,
                fieldName,
                request.Time,
                request.SamplePoints,
                _runner,
                CancellationToken.None);

            result.Source = caseHandle;

            if (binding != null)
            {
                result.Canonical = binding.Canonical;
                if (binding.DerivationNote != null)
                    result.Warnings.Add($"{fieldName}: {binding.DerivationNote}.");
            }

            // A steady RANS field is the converged state, not a sample of a fluctuating one,
            // so it is reported as instantaneous at its own iteration count.
            result.Averaging = FieldAveraging.Instantaneous;
            result.Fidelity = FidelityTier.Engineering;

            return result;
        }

        /// <summary>
        /// The read instruction for a request, whether it named a quantity or an OpenFOAM
        /// field directly. An unrecognised native name is still passed through, because a
        /// case can hold fields the vocabulary has never heard of.
        /// </summary>
        private static FieldBinding ResolveBinding(FieldReadRequest request)
        {
            if (request.Canonical.HasValue)
            {
                if (OpenFoamFieldVocabulary.Instance.TryResolve(request.Canonical.Value, out var binding))
                    return binding;

                throw new InvalidOperationException(
                    $"OpenFOAM does not store {CanonicalFields.Label(request.Canonical.Value)} " +
                    "in an incompressible wind case.");
            }

            if (OpenFoamFieldVocabulary.Instance.TryInterpret(request.EngineFieldName, out var canonical) &&
                OpenFoamFieldVocabulary.Instance.TryResolve(canonical, out var named))
                return named;

            return null;
        }
    }
}
