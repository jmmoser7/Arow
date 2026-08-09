using System;
using Grasshopper.Kernel;
using AeroGH.Core;

namespace AeroGH.Components.ValueLists
{
    // Ribbon order within 00 | Lists follows GH_Exposure and mirrors the pipeline:
    // primary = solver/mesh setup, secondary = domain/boundary, tertiary = results/viz.

    public sealed class EngineValueList : AeroValueList
    {
        public EngineValueList()
            : base(
                "Engine",
                "VL Engine",
                "CFD engine for Solver Settings, Auto Mesh, and Install Engines.",
                new[]
                {
                    ("OpenFOAM", "OpenFOAM"),
                    ("OpenLB", "OpenLB"),
                    ("FluidX3D", "FluidX3D"),
                    ("FFD", "FFD"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListEngine);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }

    public sealed class TurbulenceValueList : AeroValueList
    {
        public TurbulenceValueList()
            : base(
                "Turbulence Model",
                "VL Turbulence",
                "Turbulence closure for Solver Settings and Wind Simulation.",
                new[]
                {
                    ("laminar", "laminar"),
                    ("kEpsilon", "kEpsilon"),
                    ("kOmegaSST", "kOmegaSST"),
                    ("realizableKEpsilon", "realizableKEpsilon"),
                    ("LesSmagorinsky", "LesSmagorinsky"),
                },
                defaultIndex: 2)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListTurbulence);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }

    public sealed class SchemeValueList : AeroValueList
    {
        public SchemeValueList()
            : base(
                "Scheme Preset",
                "VL Scheme",
                "Numerical scheme preset: robust, balanced, or accurate.",
                new[]
                {
                    ("robust", "robust"),
                    ("balanced", "balanced"),
                    ("accurate", "accurate"),
                },
                defaultIndex: 1)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListScheme);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }

    public sealed class StudyTypeValueList : AeroValueList
    {
        public StudyTypeValueList()
            : base(
                "Study Type",
                "VL Study",
                "Study category for Solver Settings: wind, transient, buoyancy, or ventilation.",
                new[]
                {
                    ("wind", "wind"),
                    ("transient", "transient"),
                    ("buoyancy", "buoyancy"),
                    ("ventilation", "ventilation"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListStudyType);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }

    public sealed class MeshQualityValueList : AeroValueList
    {
        public MeshQualityValueList()
            : base(
                "Mesh Quality",
                "VL MeshQ",
                "Mesh quality preset for Auto Mesh: draft, balanced, or fine.",
                new[]
                {
                    ("draft", "draft"),
                    ("balanced", "balanced"),
                    ("fine", "fine"),
                },
                defaultIndex: 1)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListMeshQuality);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }

    /// <summary>
    /// Retired: Wind Domain Box no longer has a Preset input (clearances are world units).
    /// Kept hidden so old definitions that contain this object still load.
    /// </summary>
    public sealed class DomainPresetValueList : AeroValueList
    {
        public DomainPresetValueList()
            : base(
                "Domain Preset",
                "VL Domain",
                "Retired. Wind Domain Box clearances are model units; this list is unused.",
                new[]
                {
                    ("Guideline", "Guideline"),
                    ("Compact", "Compact"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListDomainPreset);
        public override GH_Exposure Exposure => GH_Exposure.hidden;
    }

    public sealed class BoundaryTypeValueList : AeroValueList
    {
        public BoundaryTypeValueList()
            : base(
                "Boundary Type",
                "VL BndType",
                "Boundary kind for Boundary Tag: wall, inlet, outlet, slip, symmetry, or ground.",
                new[]
                {
                    ("wall", "wall"),
                    ("inlet", "inlet"),
                    ("outlet", "outlet"),
                    ("slip", "slip"),
                    ("symmetry", "symmetry"),
                    ("ground", "ground"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListBoundaryType);
        public override GH_Exposure Exposure => GH_Exposure.secondary;
    }

    public sealed class ThermalModeValueList : AeroValueList
    {
        public ThermalModeValueList()
            : base(
                "Thermal Mode",
                "VL Thermal",
                "Thermal boundary mode: fixedT, heatFlux, or adiabatic.",
                new[]
                {
                    ("fixedT", "fixedT"),
                    ("heatFlux", "heatFlux"),
                    ("adiabatic", "adiabatic"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListThermalMode);
        public override GH_Exposure Exposure => GH_Exposure.secondary;
    }

    public sealed class OpeningTypeValueList : AeroValueList
    {
        public OpeningTypeValueList()
            : base(
                "Opening Type",
                "VL Opening",
                "Opening / vent type: inlet, outlet, or pressure.",
                new[]
                {
                    ("inlet", "inlet"),
                    ("outlet", "outlet"),
                    ("pressure", "pressure"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListOpeningType);
        public override GH_Exposure Exposure => GH_Exposure.secondary;
    }

    public sealed class FieldNameValueList : AeroValueList
    {
        public FieldNameValueList()
            : base(
                "Field Name",
                "VL Field",
                "Result field name for Load Results, Probe Points, Section Plane, and Surface Field.",
                new[]
                {
                    ("U (velocity)", "U"),
                    ("p (pressure)", "p"),
                    ("T (temperature)", "T"),
                    ("k (TKE)", "k"),
                    ("epsilon", "epsilon"),
                    ("omega", "omega"),
                    ("nut", "nut"),
                    ("rho (density)", "rho"),
                    ("age (age of air)", "age"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListFieldName);
        public override GH_Exposure Exposure => GH_Exposure.tertiary;
    }

    public sealed class LegendPresetValueList : AeroValueList
    {
        public LegendPresetValueList()
            : base(
                "Legend Preset",
                "VL Legend",
                "Colour legend preset for Result Legend: velocity, pressure, or comfort.",
                new[]
                {
                    ("velocity", "velocity"),
                    ("pressure", "pressure"),
                    ("comfort", "comfort"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListLegendPreset);
        public override GH_Exposure Exposure => GH_Exposure.tertiary;
    }

    public sealed class ComfortCriterionValueList : AeroValueList
    {
        public ComfortCriterionValueList()
            : base(
                "Comfort Criterion",
                "VL Comfort",
                "Pedestrian wind comfort standard: Lawson, NEN, or Davenport.",
                new[]
                {
                    ("Lawson", "Lawson"),
                    ("NEN", "NEN"),
                    ("Davenport", "Davenport"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListComfortCriterion);
        public override GH_Exposure Exposure => GH_Exposure.tertiary;
    }

    public sealed class TemplateValueList : AeroValueList
    {
        public TemplateValueList()
            : base(
                "Template Study",
                "VL Template",
                "Study template for Template Loader: wind, terrain, buoyancy, or streamer.",
                new[]
                {
                    ("wind", "wind"),
                    ("terrain", "terrain"),
                    ("buoyancy", "buoyancy"),
                    ("streamer", "streamer"),
                },
                defaultIndex: 0)
        { }

        public override Guid ComponentGuid => new Guid(GuidRegistry.ValueListTemplate);
        public override GH_Exposure Exposure => GH_Exposure.tertiary;
    }
}
