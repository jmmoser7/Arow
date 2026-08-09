namespace AeroGH.Core
{
    /// <summary>
    /// Centralized Grasshopper tab/panel names. Every AeroGH component MUST use
    /// <see cref="Tab"/> as its category and one of the panel constants below as its
    /// subcategory, so the ribbon stays consistent across all sub-agent workstreams.
    /// </summary>
    public static class AeroCategories
    {
        public const string Tab = "AeroGH";

        // Panels are ordered with a numeric prefix so the Grasshopper ribbon renders
        // them in pipeline order (pickers -> domain -> BCs -> mesh -> solve -> post)
        // instead of alphabetically.
        public const string Lists = "00 | Lists";
        public const string Geometry = "01 | Geometry";
        public const string Boundary = "02 | Boundary";
        public const string Meshing = "03 | Meshing";
        public const string Solver = "04 | Solver";
        public const string Buoyancy = "05 | Buoyancy";
        public const string Results = "06 | Results";
        public const string Visualization = "07 | Visualization";
        public const string Climate = "08 | Wind & Climate";
        public const string Utilities = "09 | Utilities";
    }
}
