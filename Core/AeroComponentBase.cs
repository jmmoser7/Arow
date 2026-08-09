using System;
using System.Collections;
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
    ///   - optional declarative outputs with Primary/Optional disclosure tiers,
    ///   - right-click menus to reveal/hide Optional inputs and outputs,
    ///   - by-name data access (robust to hidden params shifting indices),
    ///   - a diagnostics funnel that turns engine errors into readable guidance,
    ///   - serialization of which optional params are visible.
    /// Subclasses implement <see cref="RegisterAeroInputs"/> and
    /// <see cref="AeroSolveInstance"/>. Outputs use either
    /// <see cref="RegisterAeroOutputs"/> (collapsible) or
    /// <see cref="RegisterStandardOutputs"/> (always-visible legacy path).
    /// </summary>
    public abstract class AeroComponentBase : GH_Component, IGH_VariableParameterComponent
    {
        private AeroInputs _inputs;
        private AeroOutputs _outputs;
        private readonly HashSet<string> _visibleOptional = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _visibleOptionalOutputs = new HashSet<string>(StringComparer.Ordinal);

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

        /// <summary>Cached declared collapsible outputs (built once; empty when using the legacy path).</summary>
        protected AeroOutputs Outputs
        {
            get
            {
                if (_outputs == null)
                {
                    _outputs = new AeroOutputs();
                    RegisterAeroOutputs(_outputs);
                }
                return _outputs;
            }
        }

        private bool UsesAeroOutputs => Outputs.Defs.Count > 0;

        // ---- Subclass contract --------------------------------------------

        /// <summary>Declare inputs (Primary shown by default, Optional hidden behind the menu).</summary>
        protected abstract void RegisterAeroInputs(AeroInputs inputs);

        /// <summary>
        /// Declare collapsible outputs. If any outputs are declared here, they are used and
        /// <see cref="RegisterStandardOutputs"/> is ignored. Leave empty to use the legacy path.
        /// </summary>
        protected virtual void RegisterAeroOutputs(AeroOutputs outputs) { }

        /// <summary>
        /// Legacy always-visible outputs. Called only when <see cref="RegisterAeroOutputs"/>
        /// declares nothing.
        /// </summary>
        protected virtual void RegisterStandardOutputs(GH_OutputParamManager pManager) { }

        /// <summary>The actual work. Use the GetData/GetDataList helpers for by-name access.</summary>
        protected abstract void AeroSolveInstance(IGH_DataAccess da);

        // ---- GH_Component overrides ---------------------------------------

        protected sealed override void RegisterInputParams(GH_InputParamManager pManager)
        {
            foreach (var def in Inputs.Defs)
            {
                if (IsInputVisible(def))
                    pManager.AddParameter(def.Factory());
            }
        }

        protected sealed override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            if (UsesAeroOutputs)
            {
                foreach (var def in Outputs.Defs)
                {
                    if (IsOutputVisible(def))
                        pManager.AddParameter(def.Factory());
                }
                return;
            }

            RegisterStandardOutputs(pManager);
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

        // ---- By-name data access (safe across hidden params) --------------

        public int InputIndex(string name) => Params.IndexOfInputParam(name);

        public int OutputIndex(string name) => Params.IndexOfOutputParam(name);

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

        public bool SetData(IGH_DataAccess da, string name, object value)
        {
            var i = OutputIndex(name);
            if (i < 0) return false;
            da.SetData(i, value);
            return true;
        }

        public bool SetDataList(IGH_DataAccess da, string name, IEnumerable list)
        {
            var i = OutputIndex(name);
            if (i < 0) return false;
            da.SetDataList(i, list);
            return true;
        }

        // ---- Stub helper (used by scaffolded, not-yet-implemented components) ----

        /// <summary>Marks a component as a not-yet-implemented stub at solve time.</summary>
        protected void ReportStub()
            => AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                "This component is scaffolded but not yet implemented.");

        // ---- Collapsible inputs: visibility logic -------------------------

        private bool IsInputVisible(AeroInputDef def)
            => def.IsPrimary || _visibleOptional.Contains(def.Name);

        private bool IsOutputVisible(AeroOutputDef def)
            => def.IsPrimary || _visibleOptionalOutputs.Contains(def.Name);

        private AeroInputDef FindInputDef(string name)
            => Inputs.Defs.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

        private AeroOutputDef FindOutputDef(string name)
            => Outputs.Defs.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

        private int DesiredInputIndex(string name)
        {
            var index = 0;
            foreach (var def in Inputs.Defs)
            {
                if (string.Equals(def.Name, name, StringComparison.Ordinal))
                    break;
                if (IsInputVisible(def))
                    index++;
            }
            return index;
        }

        private int DesiredOutputIndex(string name)
        {
            var index = 0;
            foreach (var def in Outputs.Defs)
            {
                if (string.Equals(def.Name, name, StringComparison.Ordinal))
                    break;
                if (IsOutputVisible(def))
                    index++;
            }
            return index;
        }

        private void ShowOptionalInput(string name)
        {
            if (Params.IndexOfInputParam(name) >= 0) return;
            var def = FindInputDef(name);
            if (def == null || def.IsPrimary) return;

            _visibleOptional.Add(name);
            var param = def.Factory();
            Params.RegisterInputParam(param, DesiredInputIndex(name));
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void HideOptionalInput(string name)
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

        private void ToggleOptionalInput(string name)
        {
            if (Params.IndexOfInputParam(name) >= 0)
                HideOptionalInput(name);
            else
                ShowOptionalInput(name);
        }

        private void ShowOptionalOutput(string name)
        {
            if (Params.IndexOfOutputParam(name) >= 0) return;
            var def = FindOutputDef(name);
            if (def == null || def.IsPrimary) return;

            _visibleOptionalOutputs.Add(name);
            var param = def.Factory();
            Params.RegisterOutputParam(param, DesiredOutputIndex(name));
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void HideOptionalOutput(string name)
        {
            var i = Params.IndexOfOutputParam(name);
            if (i < 0)
            {
                _visibleOptionalOutputs.Remove(name);
                return;
            }

            var param = Params.Output[i];
            if (param.Recipients.Count > 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"Disconnect '{name}' recipients before hiding it.");
                return;
            }

            _visibleOptionalOutputs.Remove(name);
            Params.UnregisterOutputParameter(param);
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void ToggleOptionalOutput(string name)
        {
            if (Params.IndexOfOutputParam(name) >= 0)
                HideOptionalOutput(name);
            else
                ShowOptionalOutput(name);
        }

        // ---- Right-click menu ---------------------------------------------

        public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalMenuItems(menu);

            var optionalInputs = Inputs.Defs.Where(d => !d.IsPrimary).ToList();
            if (optionalInputs.Count > 0)
            {
                Menu_AppendSeparator(menu);
                var root = Menu_AppendItem(menu, "Show inputs");

                foreach (var def in optionalInputs)
                {
                    var visible = Params.IndexOfInputParam(def.Name) >= 0;
                    var capturedName = def.Name;
                    Menu_AppendItem(root.DropDown, def.Name, (s, e) => ToggleOptionalInput(capturedName), true, visible);
                }

                Menu_AppendSeparator(root.DropDown);
                Menu_AppendItem(root.DropDown, "Show all", (s, e) =>
                {
                    foreach (var def in optionalInputs)
                        if (Params.IndexOfInputParam(def.Name) < 0)
                            ShowOptionalInput(def.Name);
                });
                Menu_AppendItem(root.DropDown, "Hide all (unconnected)", (s, e) =>
                {
                    foreach (var def in optionalInputs)
                        HideOptionalInput(def.Name);
                });
            }

            if (!UsesAeroOutputs) return;

            var optionalOutputs = Outputs.Defs.Where(d => !d.IsPrimary).ToList();
            if (optionalOutputs.Count == 0) return;

            Menu_AppendSeparator(menu);
            var outRoot = Menu_AppendItem(menu, "Show outputs");

            foreach (var def in optionalOutputs)
            {
                var visible = Params.IndexOfOutputParam(def.Name) >= 0;
                var capturedName = def.Name;
                Menu_AppendItem(outRoot.DropDown, def.Name, (s, e) => ToggleOptionalOutput(capturedName), true, visible);
            }

            Menu_AppendSeparator(outRoot.DropDown);
            Menu_AppendItem(outRoot.DropDown, "Show all", (s, e) =>
            {
                foreach (var def in optionalOutputs)
                    if (Params.IndexOfOutputParam(def.Name) < 0)
                        ShowOptionalOutput(def.Name);
            });
            Menu_AppendItem(outRoot.DropDown, "Hide all (unconnected)", (s, e) =>
            {
                foreach (var def in optionalOutputs)
                    HideOptionalOutput(def.Name);
            });
        }

        // ---- IGH_VariableParameterComponent (menu-driven, not ZUI +/-) ----

        // Return false so the confusing ZUI insert/remove "+/-" zippers never appear;
        // optional params are managed exclusively through the right-click menu.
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

            if (!UsesAeroOutputs) return;

            foreach (var def in Outputs.Defs)
            {
                var i = Params.IndexOfOutputParam(def.Name);
                if (i < 0) continue;
                var p = Params.Output[i];
                p.Name = def.Name;
                p.NickName = def.NickName;
                p.Description = def.Description;
                p.Access = def.Access;
            }
        }

        // ---- Serialization of visible-optional state ----------------------

        public override bool Write(GH_IWriter writer)
        {
            writer.SetString("AeroVisibleOptional", string.Join("|", _visibleOptional));
            writer.SetString("AeroVisibleOptionalOutputs", string.Join("|", _visibleOptionalOutputs));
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

            foreach (var name in _visibleOptional.ToList())
            {
                if (Params.IndexOfInputParam(name) < 0)
                {
                    var def = FindInputDef(name);
                    if (def != null && !def.IsPrimary)
                        Params.RegisterInputParam(def.Factory(), DesiredInputIndex(name));
                }
            }

            _visibleOptionalOutputs.Clear();
            if (reader.ItemExists("AeroVisibleOptionalOutputs"))
            {
                var raw = reader.GetString("AeroVisibleOptionalOutputs") ?? string.Empty;
                foreach (var name in raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                    _visibleOptionalOutputs.Add(name);
            }

            if (UsesAeroOutputs)
            {
                foreach (var name in _visibleOptionalOutputs.ToList())
                {
                    if (Params.IndexOfOutputParam(name) < 0)
                    {
                        var def = FindOutputDef(name);
                        if (def != null && !def.IsPrimary)
                            Params.RegisterOutputParam(def.Factory(), DesiredOutputIndex(name));
                    }
                }
            }

            return ok;
        }
    }
}
