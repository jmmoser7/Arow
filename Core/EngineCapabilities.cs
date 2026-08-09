using System.Collections.Generic;
using System.Linq;
using AeroGH.Core.Model;

namespace AeroGH.Core
{
    /// <summary>How much a capability gap matters to the answer.</summary>
    public enum CapabilitySeverity
    {
        /// <summary>The engine handles the request differently but faithfully.</summary>
        Info = 0,
        /// <summary>Something the case asked for will not be represented.</summary>
        Warning = 1,
    }

    /// <summary>One thing an engine cannot do with a case, stated plainly.</summary>
    public sealed class CapabilityNote
    {
        public CapabilitySeverity Severity { get; set; }
        public string Message { get; set; }

        public CapabilityNote() { }

        public CapabilityNote(CapabilitySeverity severity, string message)
        {
            Severity = severity;
            Message = message;
        }

        public override string ToString() => Message;
    }

    /// <summary>
    /// What an engine can and cannot represent.
    ///
    /// The flags that matter are not the flattering ones. Whether a backend can apply an
    /// aerodynamic roughness length, resolve a near-wall layer, or reach a steady state
    /// decides whether its numbers mean anything for the question being asked - and a
    /// backend that cannot do those things still runs happily and still returns plausible
    /// values.
    ///
    /// <see cref="Explain"/> reports only gaps that depend on the case: something the
    /// user asked for that this engine will not honour. Permanent engine traits (preview
    /// tier, no wall functions, time-averaged steady) are Info notes for the report and
    /// component description — never a Warning that fires on every successful solve.
    /// </summary>
    public sealed class EngineCapabilities
    {
        // ---- what questions it can answer ----

        public StudyType[] SupportedStudies { get; set; } = { StudyType.SteadyWind };

        /// <summary>True if the engine iterates to a steady state rather than time-averaging one.</summary>
        public bool SupportsSteadyState { get; set; } = true;

        public bool SupportsTransient { get; set; }

        public bool SupportsBuoyancy { get; set; }

        public bool SupportsMultiDirection { get; set; }

        // ---- how it discretizes ----

        public DiscretizationStrategy Discretization { get; set; } = DiscretizationStrategy.BodyFittedUnstructured;

        /// <summary>Can refine cells locally instead of resolving the whole domain at one size.</summary>
        public bool SupportsLocalRefinement { get; set; } = true;

        /// <summary>Can grow prism layers on walls to resolve the boundary layer.</summary>
        public bool SupportsPrismLayers { get; set; } = true;

        /// <summary>Can build the domain in an arbitrary frame rather than only axis-aligned.</summary>
        public bool SupportsNonAxisAlignedDomain { get; set; } = true;

        public bool RequiresWatertightGeometry { get; set; } = true;

        // ---- how it treats walls ----

        /// <summary>Has wall functions, so a coarse near-wall cell is still modelled.</summary>
        public bool SupportsWallFunctions { get; set; } = true;

        /// <summary>Can impose an aerodynamic roughness length on the ground.</summary>
        public bool SupportsRoughnessZ0 { get; set; } = true;

        // ---- how it runs ----

        public bool SupportsGpu { get; set; }

        /// <summary>The case is source code that has to be compiled before it can run.</summary>
        public bool RequiresCompile { get; set; }

        /// <summary>Boundary kinds the engine can actually place. Others are reported as dropped.</summary>
        public BoundaryKind[] SupportedBoundaryKinds { get; set; } =
        {
            BoundaryKind.AblInflow, BoundaryKind.UniformInflow, BoundaryKind.Outlet,
            BoundaryKind.Wall, BoundaryKind.Ground, BoundaryKind.Slip, BoundaryKind.Symmetry,
        };

        /// <summary>How much trust results from this engine carry.</summary>
        public FidelityTier Tier { get; set; } = FidelityTier.Engineering;

        /// <summary>
        /// Everything about this case the engine will not do as asked. An empty list means
        /// the case is fully representable, not that it is accurate.
        /// </summary>
        public IReadOnlyList<CapabilityNote> Explain(CaseIntent intent)
        {
            var notes = new List<CapabilityNote>();
            if (intent == null) return notes;

            ExplainStudy(intent, notes);
            ExplainWalls(intent, notes);
            ExplainResolution(intent, notes);
            ExplainBoundaries(intent, notes);

            if (Tier == FidelityTier.Preview)
            {
                // Identity of the engine, not a fault of the case. Surfaces as a report
                // line / description, not a Warning balloon.
                var walls = SupportsWallFunctions
                    ? "use it to compare options and see flow patterns"
                    : "bounce-back walls only (no wall functions), so use it to compare options and see flow patterns";
                notes.Add(new CapabilityNote(CapabilitySeverity.Info,
                    $"This engine is a preview tier: {walls}, not to certify a comfort criterion."));
            }

            return notes;
        }

        private void ExplainStudy(CaseIntent intent, List<CapabilityNote> notes)
        {
            var study = intent.Study?.Type ?? StudyType.SteadyWind;

            if (SupportedStudies != null && !SupportedStudies.Contains(study))
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Warning,
                    $"This engine does not support a {study} study. Choose another engine or another study type."));
                return;
            }

            if (study == StudyType.SteadyWind && !SupportsSteadyState)
            {
                var washout = (intent.Study?.WashoutFraction ?? 0.5) * 100.0;
                notes.Add(new CapabilityNote(CapabilitySeverity.Info,
                    $"This engine is inherently transient, so the steady result is a time average taken " +
                    $"after the first {washout:0}% of the run has washed the start-up transient out. " +
                    "It is not the same quantity a steady solver converges to, though it should be close."));
            }

            if (study == StudyType.Buoyancy && !SupportsBuoyancy)
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Warning,
                    "Buoyancy is not available on this engine; the run will be isothermal."));
            }
        }

        private void ExplainWalls(CaseIntent intent, List<CapabilityNote> notes)
        {
            // Lack of wall functions is a permanent engine trait (covered by the preview-tier
            // Info note and the component description). Only warn when this case asks for a
            // wall treatment the engine will silently drop.
            var inflow = intent.PrimaryInflow();
            var wantsRoughness = inflow != null &&
                                 inflow.Kind == BoundaryKind.AblInflow &&
                                 inflow.RoughnessZ0 > 0;

            if (wantsRoughness && !SupportsRoughnessZ0)
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Warning,
                    $"The inflow specifies an aerodynamic roughness of z0 = {inflow.RoughnessZ0:0.###} m, which " +
                    "this engine cannot impose. The ground is treated as a smooth no-slip wall, so the profile " +
                    "will not stay in equilibrium as it crosses the domain and near-ground speeds will be off."));
            }
        }

        private void ExplainResolution(CaseIntent intent, List<CapabilityNote> notes)
        {
            var resolution = intent.Resolution;

            if (resolution != null && resolution.Refinements.Count > 0 && !SupportsLocalRefinement)
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Warning,
                    $"{resolution.Refinements.Count} refinement region(s) will be ignored: this engine uses one " +
                    "cell size everywhere. Set the cell size for the detail you need and check the cost estimate."));
            }

            if (resolution?.Advanced != null &&
                resolution.Advanced.TryGet<int>(SettingsSchema.LayerCount, out var layers) &&
                layers > 0 && !SupportsPrismLayers)
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Warning,
                    $"{layers} prism layer(s) were requested but this engine cannot grow them."));
            }

            if (intent.Domain != null && intent.Domain.IsOriented && !SupportsNonAxisAlignedDomain)
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Info,
                    "The domain is aligned to the wind, but this engine's grid is axis-aligned. The geometry is " +
                    "rotated into the grid instead, which gives the same flow but staircases the surfaces " +
                    "differently for each wind direction."));
            }
        }

        private void ExplainBoundaries(CaseIntent intent, List<CapabilityNote> notes)
        {
            if (SupportedBoundaryKinds == null) return;

            var dropped = intent.Boundaries
                .Where(bc => bc != null && !SupportedBoundaryKinds.Contains(bc.Kind))
                .Select(bc => bc.Kind)
                .Distinct()
                .ToList();

            foreach (var kind in dropped)
            {
                notes.Add(new CapabilityNote(CapabilitySeverity.Warning,
                    $"{kind} boundaries are not implemented on this engine and will be ignored."));
            }
        }
    }
}
