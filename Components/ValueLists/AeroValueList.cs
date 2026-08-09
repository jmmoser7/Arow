using System;
using System.Collections.Generic;
using System.Drawing;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using AeroGH.Core;

namespace AeroGH.Components.ValueLists
{
    /// <summary>
    /// Base for AeroGH dropdown value lists. Emits quoted string expressions that
    /// match the free-text parsers on Solver / Boundary / Meshing / Results inputs.
    /// </summary>
    public abstract class AeroValueList : GH_ValueList
    {
        protected AeroValueList(
            string name,
            string nickName,
            string description,
            IReadOnlyList<(string Display, string Value)> items,
            int defaultIndex = 0)
        {
            Name = name;
            NickName = nickName;
            Description = description;
            Category = AeroCategories.Tab;
            SubCategory = AeroCategories.Lists;
            ListMode = GH_ValueListMode.DropDown;

            ListItems.Clear();
            foreach (var item in items)
                ListItems.Add(new GH_ValueListItem(item.Display, Quote(item.Value)));

            if (ListItems.Count > 0)
                SelectItem(Math.Max(0, Math.Min(defaultIndex, ListItems.Count - 1)));
        }

        /// <summary>GH_ValueList evaluates expressions; quote so text params receive strings.</summary>
        private static string Quote(string value)
        {
            if (value == null) return "\"\"";
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        protected override Bitmap Icon => null;
    }
}
