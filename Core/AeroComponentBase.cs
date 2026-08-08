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
    ///   - declarative inputs, all shown by default; Optional ones may be collapsed,
    ///   - a right-click "Optional inputs" menu to collapse/restore them,
    ///   - by-name data access (robust to hidden inputs shifting indices),
    ///   - a diagnostics funnel that turns engine errors into readable guidance,
    ///   - serialization of which optional inputs are visible.
    /// Subclasses implement <see cref="RegisterAeroInputs"/>, <see cref="RegisterOutputParams"/>,
    /// and <see cref="AeroSolveInstance"/>.
    /// </summary>
    public abstract class AeroComponentBase : GH_Component, IGH_VariableParameterComponent
    {
        private AeroInputs _inputs;
        private AeroOutputs _outputs;

        // Which optional params the user has explicitly collapsed. Everything a
        // component declares is shown by default: a knob nobody can find is a knob
        // that does not exist, and hunting through a submenu to reveal one is worse
        // than a tall capsule.
        private readonly HashSet<string> _hiddenOptional = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _hiddenOptionalOutputs = new HashSet<string>(StringComparer.Ordinal);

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

        /// <summary>Cached declared outputs (built once). Empty unless the component opts in.</summary>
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

        // ---- Subclass contract --------------------------------------------

        /// <summary>Declare inputs (Primary shown by default, Optional hidden behind the menu).</summary>
        protected abstract void RegisterAeroInputs(AeroInputs inputs);

        /// <summary>
        /// Declare outputs with the same Primary/Optional disclosure as inputs. Components
        /// that override this must not also override <see cref="RegisterOutputParams"/>,
        /// and must publish results with the by-name <c>SetData</c> helpers, because a
        /// hidden output shifts every index after it.
        /// </summary>
        protected virtual void RegisterAeroOutputs(AeroOutputs outputs) { }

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

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            foreach (var def in Outputs.Defs)
            {
                if (IsVisible(def))
                    pManager.AddParameter(def.Factory());
            }
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            _awaitingInputs.Clear();
            try
            {
                AeroSolveInstance(DA);
            }
            catch (Exception ex)
            {
                var err = AeroDiagnostics.Translate(ex);
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, err.ToString());
            }

            ApplyAwaitingInputMessage();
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

        public int OutputIndex(string name) => Params.IndexOfOutputParam(name);

        /// <summary>
        /// Publish a result by output name. Returns false when the output is currently
        /// collapsed, which is not a problem: the caller simply has nowhere to put it.
        /// </summary>
        public bool SetData(IGH_DataAccess da, string name, object value)
        {
            var i = OutputIndex(name);
            return i >= 0 && da.SetData(i, value);
        }

        public bool SetDataList(IGH_DataAccess da, string name, System.Collections.IEnumerable values)
        {
            var i = OutputIndex(name);
            return i >= 0 && da.SetDataList(i, values);
        }

        /// <summary>True if the named optional input is currently connected (has sources).</summary>
        public bool InputHasData(string name)
        {
            var i = InputIndex(name);
            return i >= 0 && Params.Input[i].SourceCount > 0;
        }

        // ---- Unwired inputs are a state, not an error ---------------------

        private readonly List<string> _awaitingInputs = new List<string>();

        /// <summary>
        /// True when the named input can supply data: it is wired to something, or it
        /// carries data the user typed or a default the component set.
        /// </summary>
        public bool InputIsSupplied(string name)
        {
            var i = InputIndex(name);
            if (i < 0) return false;
            var p = Params.Input[i];
            return p.SourceCount > 0 || p.VolatileDataCount > 0;
        }

        /// <summary>True while at least one required input is still unwired.</summary>
        public bool IsAwaitingInput => _awaitingInputs.Count > 0;

        /// <summary>
        /// Gate a required input. Returns false when the input has nothing to give, and in
        /// that case reports a problem only if the user actually supplied something the
        /// component could not use. An unwired input just labels the capsule.
        /// </summary>
        public bool RequireInput(string name, string unreadableMessage = null)
        {
            if (InputIsSupplied(name))
                return true;

            if (!_awaitingInputs.Contains(name))
                _awaitingInputs.Add(name);
            return false;
        }

        /// <summary>
        /// Call after <see cref="RequireInput"/> passed but the value still could not be read.
        /// This is a genuine error: data arrived and the component rejected it.
        /// </summary>
        public void ReportUnusableInput(string name, string detail = null)
            => AddRuntimeMessage(GH_RuntimeMessageLevel.Error,
                detail ?? $"'{name}' was supplied but could not be read as the expected type.");

        /// <summary>Labels the capsule with what the component is still waiting for.</summary>
        protected void ApplyAwaitingInputMessage()
        {
            if (_awaitingInputs.Count > 0)
                Message = "needs " + string.Join(", ", _awaitingInputs);
        }

        // ---- Stub helper (used by scaffolded, not-yet-implemented components) ----

        /// <summary>Marks a component as a not-yet-implemented stub at solve time.</summary>
        protected void ReportStub()
            => AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                "This component is scaffolded but not yet implemented.");

        // ---- Collapsible inputs: visibility logic -------------------------

        private bool IsVisible(AeroInputDef def)
            => def.IsPrimary || !_hiddenOptional.Contains(def.Name);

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

            _hiddenOptional.Remove(name);
            var param = def.Factory();
            Params.RegisterInputParam(param, DesiredInputIndex(name));
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void HideOptional(string name)
        {
            var def = FindDef(name);
            if (def == null || def.IsPrimary) return;

            var i = Params.IndexOfInputParam(name);
            if (i < 0)
            {
                _hiddenOptional.Add(name);
                return;
            }

            var param = Params.Input[i];
            if (param.SourceCount > 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"Disconnect '{name}' before hiding it.");
                return;
            }

            _hiddenOptional.Add(name);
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

        // ---- Collapsible outputs ------------------------------------------

        private bool IsVisible(AeroOutputDef def)
            => def.IsPrimary || !_hiddenOptionalOutputs.Contains(def.Name);

        private AeroOutputDef FindOutputDef(string name)
            => Outputs.Defs.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

        private int DesiredOutputIndex(string name)
        {
            var index = 0;
            foreach (var def in Outputs.Defs)
            {
                if (string.Equals(def.Name, name, StringComparison.Ordinal))
                    break;
                if (IsVisible(def))
                    index++;
            }
            return index;
        }

        private void ShowOptionalOutput(string name)
        {
            if (Params.IndexOfOutputParam(name) >= 0) return;
            var def = FindOutputDef(name);
            if (def == null || def.IsPrimary) return;

            _hiddenOptionalOutputs.Remove(name);
            Params.RegisterOutputParam(def.Factory(), DesiredOutputIndex(name));
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void HideOptionalOutput(string name)
        {
            var def = FindOutputDef(name);
            if (def == null || def.IsPrimary) return;

            var i = Params.IndexOfOutputParam(name);
            if (i < 0)
            {
                _hiddenOptionalOutputs.Add(name);
                return;
            }

            var param = Params.Output[i];
            if (param.Recipients.Count > 0)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning,
                    $"Disconnect '{name}' before hiding it.");
                return;
            }

            _hiddenOptionalOutputs.Add(name);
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

            var optional = Inputs.Defs.Where(d => !d.IsPrimary).ToList();
            var optionalOutputs = Outputs.Defs.Where(d => !d.IsPrimary).ToList();
            if (optional.Count == 0 && optionalOutputs.Count == 0) return;

            Menu_AppendSeparator(menu);

            if (optional.Count > 0)
            {
                var root = Menu_AppendItem(menu, "Optional inputs");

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

            if (optionalOutputs.Count > 0)
            {
                var root = Menu_AppendItem(menu, "Optional outputs");

                foreach (var def in optionalOutputs)
                {
                    var visible = Params.IndexOfOutputParam(def.Name) >= 0;
                    var capturedName = def.Name;
                    Menu_AppendItem(root.DropDown, def.Name, (s, e) => ToggleOptionalOutput(capturedName), true, visible);
                }

                Menu_AppendSeparator(root.DropDown);
                Menu_AppendItem(root.DropDown, "Show all", (s, e) =>
                {
                    foreach (var def in optionalOutputs)
                        if (Params.IndexOfOutputParam(def.Name) < 0)
                            ShowOptionalOutput(def.Name);
                });
                Menu_AppendItem(root.DropDown, "Hide all (unconnected)", (s, e) =>
                {
                    foreach (var def in optionalOutputs)
                        HideOptionalOutput(def.Name);
                });
            }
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
                p.Optional = true;
            }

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
            writer.SetString("AeroHiddenOptional", string.Join("|", _hiddenOptional));
            writer.SetString("AeroHiddenOptionalOutputs", string.Join("|", _hiddenOptionalOutputs));
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            var ok = base.Read(reader);

            ReadNameSet(reader, "AeroHiddenOptional", _hiddenOptional);
            ReadNameSet(reader, "AeroHiddenOptionalOutputs", _hiddenOptionalOutputs);

            // base.Read rebuilds the parameter list from the file, so a component that
            // gained inputs since the definition was saved comes back with the old set
            // and the new inputs are simply absent. Reconcile against what the component
            // declares now, or adding an input would never reach an existing file.
            Reconcile();

            return ok;
        }

        private static void ReadNameSet(GH_IReader reader, string key, HashSet<string> into)
        {
            into.Clear();
            if (!reader.ItemExists(key)) return;
            var raw = reader.GetString(key) ?? string.Empty;
            foreach (var name in raw.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                into.Add(name);
        }

        /// <summary>
        /// Bring the live parameter list back in line with what the component declares:
        /// drop params that no longer exist or are collapsed, then insert any missing
        /// visible ones at their declared position. Wired params are never removed --
        /// silently cutting a user's wire is worse than showing a stale input.
        /// </summary>
        private void Reconcile()
        {
            if (Inputs.Defs.Count > 0) ReconcileInputs();

            // Components that override RegisterOutputParams directly declare nothing
            // here, and an empty declaration must not be read as "remove everything".
            if (Outputs.Defs.Count > 0) ReconcileOutputs();

            Params.OnParametersChanged();
            VariableParameterMaintenance();
        }

        private void ReconcileInputs()
        {
            foreach (var p in Params.Input.ToList())
            {
                var def = FindDef(p.Name);
                if ((def == null || !IsVisible(def)) && p.SourceCount == 0)
                    Params.UnregisterInputParameter(p);
            }

            var slot = 0;
            foreach (var def in Inputs.Defs)
            {
                if (!IsVisible(def)) continue;
                if (Params.IndexOfInputParam(def.Name) < 0)
                    Params.RegisterInputParam(def.Factory(), Math.Min(slot, Params.Input.Count));
                slot++;
            }
        }

        private void ReconcileOutputs()
        {
            foreach (var p in Params.Output.ToList())
            {
                var def = FindOutputDef(p.Name);
                if ((def == null || !IsVisible(def)) && p.Recipients.Count == 0)
                    Params.UnregisterOutputParameter(p);
            }

            var slot = 0;
            foreach (var def in Outputs.Defs)
            {
                if (!IsVisible(def)) continue;
                if (Params.IndexOfOutputParam(def.Name) < 0)
                    Params.RegisterOutputParam(def.Factory(), Math.Min(slot, Params.Output.Count));
                slot++;
            }
        }
    }
}
