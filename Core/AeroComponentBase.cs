using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Grasshopper.Kernel;
using GH_IO.Serialization;

namespace AeroGH.Core
{
    /// <summary>
    /// Base class for every AeroGH component. Provides:
    ///   - declarative inputs with Primary/Optional disclosure tiers,
    ///   - a right-click "Show inputs" menu to reveal/hide Optional inputs,
    ///   - by-name data access (robust to hidden inputs shifting indices),
    ///   - a diagnostics funnel that turns engine errors into readable guidance,
    ///   - serialization of which optional inputs are visible.
    /// Subclasses implement <see cref="RegisterAeroInputs"/>, <see cref="RegisterOutputParams"/>,
    /// and <see cref="AeroSolveInstance"/>.
    /// </summary>
    public abstract class AeroComponentBase : GH_Component, IGH_VariableParameterComponent
    {
        private AeroInputs _inputs;
        private readonly HashSet<string> _visibleOptional = new HashSet<string>(StringComparer.Ordinal);

        protected AeroComponentBase(string name, string nickname, string description, string subCategory)
            : base(name, nickname, description, AeroCategories.Tab, subCategory)
        {
        }

        /// <summary>Cached declared inputs (built once).</summary>
        protected AeroInputs Inputs
        {
            get
            {
                if (_inputs == null)
                {
                    _inputs = new AeroInputs();
                    RegisterAeroInputs(_inputs);
                }
                return _inputs;
            }
        }

        // ---- Subclass contract --------------------------------------------

        /// <summary>Declare inputs (Primary shown by default, Optional hidden behind the menu).</summary>
        protected abstract void RegisterAeroInputs(AeroInputs inputs);

        /// <summary>The actual work. Use the GetData/GetDataList helpers for by-name access.</summary>
        protected abstract void AeroSolveInstance(IGH_DataAccess da);

        // ---- GH_Component overrides ---------------------------------------

        protected sealed override void RegisterInputParams(GH_InputParamManager pManager)
        {
            foreach (var def in Inputs.Defs)
            {
                if (IsVisible(def))
                    pManager.AddParameter(def.Factory());
            }
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            try
            {
                AeroSolveInstance(DA);
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }
        }

        // ---- By-name data access (safe across hidden inputs) --------------

        public int InputIndex(string name) => Params.IndexOfInputParam(name);

        public bool GetData<T>(IGH_DataAccess da, string name, ref T value)
        {
            var i = InputIndex(name);
            return i >= 0 && da.GetData(i, ref value);
        }

        public bool GetDataList<T>(IGH_DataAccess da, string name, List<T> list)
        {
            var i = InputIndex(name);
            return i >= 0 && da.GetDataList(i, list);
        }

        /// <summary>True if the named optional input is currently connected (has sources).</summary>
        public bool InputHasData(string name)
        {
            var i = InputIndex(name);
            return i >= 0 && Params.Input[i].SourceCount > 0;
        }

        // ---- Stub helper (used by scaffolded, not-yet-implemented components) ----

        /// <summary>Marks a component as a not-yet-implemented stub at solve time.</summary>
        protected void ReportStub()
            => AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                "This component is scaffolded but not yet implemented.");

        // ---- Collapsible inputs: visibility logic -------------------------

        private bool IsVisible(AeroInputDef def)
            => def.IsPrimary || _visibleOptional.Contains(def.Name);

        private AeroInputDef FindDef(string name)
            => Inputs.Defs.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

        private int DesiredInputIndex(string name)
        {
            var index = 0;
            foreach (var def in Inputs.Defs)
            {
                if (string.Equals(def.Name, name, StringComparison.Ordinal))
                    break;
                if (IsVisible(def))
                    index++;
            }
            return index;
        }

        private void ShowOptional(string name)
        {
            if (Params.IndexOfInputParam(name) >= 0) return;
            var def = FindDef(name);
            if (def == null || def.IsPrimary) return;

            _visibleOptional.Add(name);
            var param = def.Factory();
            Params.RegisterInputParam(param, DesiredInputIndex(name));
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void HideOptional(string name)
        {
            var i = Params.IndexOfInputParam(name);
            if (i < 0)
            {
                _visibleOptional.Remove(name);
                return;
            }

            var param = Params.Input[i];
            if (param.SourceCount > 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"Disconnect '{name}' before hiding it.");
                return;
            }

            _visibleOptional.Remove(name);
            Params.UnregisterInputParameter(param);
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void ToggleOptional(string name)
        {
            if (Params.IndexOfInputParam(name) >= 0)
                HideOptional(name);
            else
                ShowOptional(name);
        }

        // ---- Right-click menu ---------------------------------------------

        public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalMenuItems(menu);

            var optional = Inputs.Defs.Where(d => !d.IsPrimary).ToList();
            if (optional.Count == 0) return;

            Menu_AppendSeparator(menu);
            var root = Menu_AppendItem(menu, "Show inputs");

            foreach (var def in optional)
            {
                var visible = Params.IndexOfInputParam(def.Name) >= 0;
                var capturedName = def.Name;
                Menu_AppendItem(root.DropDown, def.Name, (s, e) => ToggleOptional(capturedName), true, visible);
            }

            Menu_AppendSeparator(root.DropDown);
            Menu_AppendItem(root.DropDown, "Show all", (s, e) =>
            {
                foreach (var def in optional)
                    if (Params.IndexOfInputParam(def.Name) < 0)
                        ShowOptional(def.Name);
            });
            Menu_AppendItem(root.DropDown, "Hide all (unconnected)", (s, e) =>
            {
                foreach (var def in optional)
                    HideOptional(def.Name);
            });
        }

        // ---- IGH_VariableParameterComponent (menu-driven, not ZUI +/-) ----

        // Return false so the confusing ZUI insert/remove "+/-" zippers never appear;
        // optional inputs are managed exclusively through the right-click menu.
        public bool CanInsertParameter(GH_ParameterSide side, int index) => false;

        public bool CanRemoveParameter(GH_ParameterSide side, int index) => false;

        public IGH_Param CreateParameter(GH_ParameterSide side, int index) => null;

        public bool DestroyParameter(GH_ParameterSide side, int index) => false;

        public void VariableParameterMaintenance()
        {
            foreach (var def in Inputs.Defs)
            {
                var i = Params.IndexOfInputParam(def.Name);
                if (i < 0) continue;
                var p = Params.Input[i];
                p.Name = def.Name;
                p.NickName = def.NickName;
                p.Description = def.Description;
                p.Access = def.Access;
                p.Optional = def.Tier == InputTier.Optional;
            }
        }

        // ---- Serialization of visible-optional state ----------------------

        public override bool Write(GH_IWriter writer)
        {
            writer.SetString("AeroVisibleOptional", string.Join("|", _visibleOptional));
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            var ok = base.Read(reader);

            _visibleOptional.Clear();
            if (reader.ItemExists("AeroVisibleOptional"))
            {
                var raw = reader.GetString("AeroVisibleOptional") ?? string.Empty;
                foreach (var name in raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                    _visibleOptional.Add(name);
            }

            // Reconcile: ensure every saved optional input actually exists. In the common
            // case Grasshopper already restored the params (preserving wires) and this is
            // a no-op; otherwise we add the missing ones so the layout matches.
            foreach (var name in _visibleOptional.ToList())
            {
                if (Params.IndexOfInputParam(name) < 0)
                {
                    var def = FindDef(name);
                    if (def != null && !def.IsPrimary)
                        Params.RegisterInputParam(def.Factory(), DesiredInputIndex(name));
                }
            }

            return ok;
        }
    }
}
