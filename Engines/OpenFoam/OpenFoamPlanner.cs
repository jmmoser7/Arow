using System;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Engines.OpenFoam
{
    /// <summary>
    /// What OpenFOAM will do with the domain: a Cartesian background grid from blockMesh,
    /// then snappyHexMesh refining down to the surface cell size and cutting the geometry
    /// out of it.
    ///
    /// The final cell count is only known once snappyHexMesh has run, because it depends on
    /// how much of the domain is near a surface. The background count is a hard floor
    /// though, and refinement only adds, so it is worth reporting up front - it is the
    /// difference between choosing to wait and being made to.
    /// </summary>
    internal sealed class OpenFoamPlanner : IDiscretizationPlanner
    {
        private readonly IScalingPolicy _scaling = new IdentityScaling();

        public DiscretizationPlan Plan(CaseIntent intent)
        {
            var resolution = intent?.Resolution ?? new ResolutionIntent { Domain = intent?.Domain };

            var backgroundCell = resolution.ResolveBaseCellSize();
            var surfaceCell = resolution.ResolveSurfaceCellSize();
            var background = resolution.EstimateBackgroundCells();

            var plan = new DiscretizationPlan
            {
                Strategy = DiscretizationStrategy.BodyFittedUnstructured,
                BackgroundCellSize = backgroundCell,
                SurfaceCellSize = surfaceCell,
                CellCount = background,
                Scaling = _scaling.Resolve(intent, backgroundCell),
                StepCount = intent?.Run?.MaxIterations,
            };

            if (background > 5_000_000)
            {
                plan.Warnings.Add(
                    $"The background grid alone is {background:N0} cells before refinement. " +
                    "Raise the target cell size, lower the cells across the building, or use the draft preset.");
            }

            var depth = resolution.ResolveRefinementDepth();
            if (depth > 5)
            {
                plan.Warnings.Add(
                    $"A refinement depth of {depth} means the surface cell is {Math.Pow(2, depth):N0} times " +
                    "smaller than the background cell, which snappyHexMesh will take a long time to reach.");
            }

            return plan.CollectScalingWarnings();
        }
    }
}
