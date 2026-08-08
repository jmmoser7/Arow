using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using Rhino.Geometry;
using AeroGH.Core;
using AeroGH.Core.Model;
using AeroGH.Goo;

namespace AeroGH.Components.Results
{
    public class SurfaceFieldComponent : AeroComponentBase
    {
        public SurfaceFieldComponent()
            : base("Surface Field", "SurfField",
                   "Map a CFD field onto surface geometry via vertex sampling.",
                   AeroCategories.Results) { }

        protected override void RegisterAeroInputs(AeroInputs inputs)
        {
            inputs.AddParam("Case", "Case", "Solved case handle.",
                            () => new Param_CaseHandle(), InputTier.Primary);
            inputs.AddGeometry("Surfaces", "S", "Surfaces to colour.", InputTier.Primary, GH_ParamAccess.list);
            inputs.AddText("Field", "F", "Field name to sample.", InputTier.Optional, "p");
        }

        protected override void RegisterOutputParams(GH_Component.GH_OutputParamManager pManager)
        {
            pManager.AddMeshParameter("Mesh", "M", "Coloured surface mesh.", GH_ParamAccess.item);
            pManager.AddNumberParameter("Values", "V", "Sampled values at vertices.", GH_ParamAccess.list);
        }

        protected override void AeroSolveInstance(IGH_DataAccess da)
        {
            var haveCase = RequireInput("Case");
            var haveSurfaces = RequireInput("Surfaces");
            if (!haveCase || !haveSurfaces)
                return;

            GH_CaseHandle caseGoo = null;
            if (!GetData(da, "Case", ref caseGoo) || caseGoo?.Value == null)
            {
                ReportUnusableInput("Case", "Case could not be read. Connect the Case output of a solver component.");
                return;
            }

            var goos = new List<IGH_Goo>();
            if (!GetDataList(da, "Surfaces", goos) || goos.Count == 0)
            {
                ReportUnusableInput("Surfaces", "Surfaces contained no usable geometry to sample.");
                return;
            }

            var caseHandle = caseGoo.Value;
            var fieldName = ResultsHelpers.ReadOptionalField(this, da, "Field", "p");

            if (!ResultsHelpers.TryResolveProvider(caseHandle, this, out var provider))
                return;

            try
            {
                var combined = new Mesh();
                var allValues = new List<double>();

                foreach (var goo in goos)
                {
                    if (!(goo is IGH_GeometricGoo geoGoo)) continue;
                    var geom = geoGoo.DuplicateGeometry();
                    if (geom == null) continue;

                    var meshes = new List<Mesh>();
                    if (geom is Brep brep)
                    {
                        var created = Mesh.CreateFromBrep(brep, MeshingParameters.Default);
                        if (created != null) meshes.AddRange(created);
                    }
                    else if (geom is Surface srf)
                    {
                        var created = Mesh.CreateFromSurface(srf);
                        if (created != null) meshes.Add(created);
                    }
                    else if (geom is Mesh m)
                        meshes.Add(m.DuplicateMesh());
                    else if (geom is Extrusion ext)
                    {
                        var created = Mesh.CreateFromBrep(ext.ToBrep(), MeshingParameters.Default);
                        if (created != null) meshes.AddRange(created);
                    }

                    foreach (var mesh in meshes)
                    {
                        var samplePoints = new List<Point3d>();
                        for (var i = 0; i < mesh.Vertices.Count; i++)
                            samplePoints.Add(mesh.Vertices[i]);

                        var field = provider.ReadField(caseHandle, fieldName, null, samplePoints);
                        if (field == null) continue;

                        var values = ResultsHelpers.ExtractValues(field);
                        ResultsHelpers.ApplyVertexColors(mesh, values);
                        combined.Append(mesh);
                        allValues.AddRange(values);
                    }
                }

                if (combined.Vertices.Count == 0)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "No mesh geometry could be built from inputs.");
                    return;
                }

                combined.Compact();
                da.SetData(0, combined);
                da.SetDataList(1, allValues);
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex, caseHandle.Engine);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        protected override System.Drawing.Bitmap Icon => AeroIcons.Get("SurfField");
        public override System.Guid ComponentGuid => new System.Guid(GuidRegistry.SurfaceField);
        public override GH_Exposure Exposure => GH_Exposure.primary;
    }
}
