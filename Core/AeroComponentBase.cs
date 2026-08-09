using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Grasshopper;
using Grasshopper.GUI;
using Grasshopper.GUI.Canvas;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Attributes;
using GH_IO.Serialization;

namespace AeroGH.Core
{
    /// <summary>
    /// Base class for every AeroGH component. Provides:
    ///   - declarative inputs on a disclosure hierarchy: Primary params are always on the
    ///     capsule, the rest are revealed in declaration order through the ZUI "+" zippers,
    ///   - a right-click list for reaching any one param out of the middle of that order,
    ///   - by-name data access (robust to hidden params shifting indices),
    ///   - a diagnostics funnel that turns engine errors into readable guidance.
    /// Subclasses implement <see cref="RegisterAeroInputs"/>, <see cref="RegisterOutputParams"/>,
    /// and <see cref="AeroSolveInstance"/>.
    /// </summary>
    /// <remarks>
    /// The disclosure model follows Rhino.Inside.Revit's ZuiComponent: which params are
    /// revealed is not tracked in a side table, it *is* the live <see cref="GH_Component.Params"/>
    /// list. Grasshopper serialises that list verbatim for any component implementing
    /// <see cref="IGH_VariableParameterComponent"/>, so save/reload, copy/paste and
    /// undo/redo all carry the user's choice for free.
    /// </remarks>
    public abstract class AeroComponentBase : GH_Component, IGH_VariableParameterComponent
    {
        private AeroInputs _inputs;
        private AeroOutputs _outputs;

        protected AeroComponentBase(string name, string nickname, string description, string subCategory)
            : base(name, nickname, description, AeroCategories.Tab, subCategory)
        {
        }

        public override void AddedToDocument(GH_Document document)
        {
            base.AddedToDocument(document);
            // Draw Full Names only rewrites NickName; keep our declared titles in sync when
            // the user toggles Display → Draw Full Names.
            CentralSettings.CanvasFullNamesChanged -= OnCanvasFullNamesChanged;
            CentralSettings.CanvasFullNamesChanged += OnCanvasFullNamesChanged;
            ApplyCanvasDisplayNames();
        }

        public override void RemovedFromDocument(GH_Document document)
        {
            CentralSettings.CanvasFullNamesChanged -= OnCanvasFullNamesChanged;
            base.RemovedFromDocument(document);
        }

        private void OnCanvasFullNamesChanged()
        {
            ApplyCanvasDisplayNames();
            // Full-name mode is a nickname rewrite; force the capsule to relayout so
            // Upstream/Downstream replace Up/Dn immediately rather than on the next solve.
            Params.OnParametersChanged();
            if (Attributes != null)
                Attributes.ExpireLayout();
            OnDisplayExpired(true);
        }

        /// <summary>
        /// Push declared Name/NickName onto live params, honouring Draw Full Names. GH paints
        /// the nickname on the capsule, so in full-name mode the nickname must be the full title
        /// (Upstream, not Up).
        /// </summary>
        private void ApplyCanvasDisplayNames() => VariableParameterMaintenance();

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
                if (def.IsPrimary)
                    pManager.AddParameter(def.Factory());
            }
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            foreach (var def in Outputs.Defs)
            {
                if (def.IsPrimary)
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

        /// <summary>
        /// True if the named input can supply a value, whether it was wired or typed
        /// straight into the parameter.
        /// </summary>
        /// <remarks>
        /// This used to test <c>SourceCount &gt; 0</c>, i.e. "is a wire attached". Every
        /// caller uses it to decide whether to read the input, so a value the user typed
        /// into an unwired parameter was silently thrown away and the hard-coded fallback
        /// used instead -- typing 300 into Max Iterations still ran 1000. Callers that
        /// genuinely need to know about wires should ask the parameter's SourceCount.
        /// </remarks>
        public bool InputHasData(string name) => InputIsSupplied(name);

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

        /// <summary>
        /// Temporary: stub components show no icon until they are implemented.
        /// Flip to true (or switch the component to <see cref="AeroIcons.Get"/>) to restore.
        /// </summary>
        protected const bool StubIconsEnabled = false;

        /// <summary>Marks a component as a not-yet-implemented stub at solve time.</summary>
        protected void ReportStub()
            => AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                "This component is scaffolded but not yet implemented.");

        /// <summary>Icon for stub components; returns null while <see cref="StubIconsEnabled"/> is false.</summary>
        protected System.Drawing.Bitmap StubIcon(string nickName)
            => StubIconsEnabled ? AeroIcons.Get(nickName, SubCategory) : null;

        /// <summary>
        /// Artwork file to draw, without extension. Defaults to the NickName; override to
        /// share one glyph between components that mean the same thing to the user.
        /// </summary>
        protected virtual string IconName => NickName;

        /// <summary>
        /// Artwork tinted for this component's ribbon panel. Implemented components inherit
        /// this and do not override <c>Icon</c>; stubs override it with
        /// <see cref="StubIcon"/> so they stay visibly blank.
        /// </summary>
        protected override System.Drawing.Bitmap Icon => AeroIcons.Get(IconName, SubCategory);

        // ---- Declared parameter slots -------------------------------------

        /// <summary>
        /// A declared parameter flattened so that inputs and outputs share one copy of the
        /// disclosure logic. Position in the list is the disclosure order.
        /// </summary>
        private struct SlotDef
        {
            public string Name;
            public bool IsPrimary;
            public Func<IGH_Param> Factory;
            public string[] FormerNames;
        }

        private List<SlotDef> _inputSlots;
        private List<SlotDef> _outputSlots;

        // Cached: CanInsertParameter and CanRemoveParameter are called for every slot on
        // every canvas redraw, so this must not allocate.
        private List<SlotDef> Slots(GH_ParameterSide side)
        {
            if (side == GH_ParameterSide.Input)
                return _inputSlots ?? (_inputSlots = Inputs.Defs
                    .Select(d => new SlotDef
                    {
                        Name = d.Name,
                        IsPrimary = d.IsPrimary,
                        Factory = d.Factory,
                        FormerNames = d.FormerNames,
                    })
                    .ToList());

            return _outputSlots ?? (_outputSlots = Outputs.Defs
                .Select(d => new SlotDef { Name = d.Name, IsPrimary = d.IsPrimary, Factory = d.Factory })
                .ToList());
        }

        private List<IGH_Param> Live(GH_ParameterSide side)
            => side == GH_ParameterSide.Input ? Params.Input : Params.Output;

        private static int SlotOf(List<SlotDef> slots, IGH_Param param)
        {
            for (var i = 0; i < slots.Count; i++)
                if (string.Equals(slots[i].Name, param.Name, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        private static int SlotOf(List<SlotDef> slots, string name)
        {
            for (var i = 0; i < slots.Count; i++)
                if (string.Equals(slots[i].Name, name, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        private static bool IsLive(List<IGH_Param> live, string name)
        {
            for (var i = 0; i < live.Count; i++)
                if (string.Equals(live[i].Name, name, StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>
        /// The declared slot that belongs in the gap above live parameter
        /// <paramref name="index"/>, or -1 when nothing is hidden there.
        /// </summary>
        /// <remarks>
        /// The gap is bounded by the declared positions of its two neighbours, so a "+"
        /// only ever offers a parameter that sorts into that exact spot and the stack stays
        /// in declaration order no matter what the user reveals. At index == Count the gap
        /// runs to the end of the declared list, which is what keeps a "+" under the bottom
        /// of the stack until everything has been revealed.
        /// </remarks>
        private int HiddenSlotInGap(GH_ParameterSide side, int index)
        {
            var slots = Slots(side);
            if (slots.Count == 0) return -1;

            var live = Live(side);
            int begin = -1, end = slots.Count;

            if (live.Count > 0)
            {
                if (index <= 0)
                    end = SlotOf(slots, live[0]);
                else if (index >= live.Count)
                    begin = SlotOf(slots, live[live.Count - 1]);
                else
                {
                    begin = SlotOf(slots, live[index - 1]);
                    end = SlotOf(slots, live[index]);
                }
            }

            if (begin < -1) begin = -1;
            if (end > slots.Count) end = slots.Count;

            for (var i = begin + 1; i < end; i++)
                if (!slots[i].IsPrimary)
                    return i;

            return -1;
        }

        /// <summary>Where a newly revealed slot has to go to keep the stack in declared order.</summary>
        private int InsertionIndex(GH_ParameterSide side, int slot)
        {
            var slots = Slots(side);
            var live = Live(side);

            var at = 0;
            while (at < live.Count)
            {
                var s = SlotOf(slots, live[at]);
                if (s < 0 || s >= slot) break;
                at++;
            }
            return at;
        }

        private bool IsUsed(GH_ParameterSide side, IGH_Param param)
            => side == GH_ParameterSide.Input ? param.SourceCount > 0 : param.Recipients.Count > 0;

        private bool Register(GH_ParameterSide side, IGH_Param param, int index)
            => side == GH_ParameterSide.Input
                ? Params.RegisterInputParam(param, index)
                : Params.RegisterOutputParam(param, index);

        private bool Unregister(GH_ParameterSide side, IGH_Param param)
            => side == GH_ParameterSide.Input
                ? Params.UnregisterInputParameter(param)
                : Params.UnregisterOutputParameter(param);

        // ---- Reveal / collapse one named parameter ------------------------

        private void RevealParameter(GH_ParameterSide side, string name)
        {
            var slots = Slots(side);
            var slot = SlotOf(slots, name);
            if (slot < 0 || IsLive(Live(side), name)) return;

            RecordUndoEvent("Show " + name);
            Register(side, slots[slot].Factory(), InsertionIndex(side, slot));
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void CollapseParameter(GH_ParameterSide side, string name)
        {
            var live = Live(side);
            var index = -1;
            for (var i = 0; i < live.Count; i++)
                if (string.Equals(live[i].Name, name, StringComparison.Ordinal)) { index = i; break; }

            if (index < 0 || !CanRemoveParameter(side, index)) return;

            RecordUndoEvent("Hide " + name);
            Unregister(side, live[index]);
            Params.OnParametersChanged();
            VariableParameterMaintenance();
            ExpireSolution(true);
        }

        private void ToggleParameter(GH_ParameterSide side, string name)
        {
            if (IsLive(Live(side), name)) CollapseParameter(side, name);
            else RevealParameter(side, name);
        }

        /// <summary>
        /// Disclose a collapsed input by name, as the right-click menu does. Public so a
        /// definition can be assembled programmatically - a template or a bench run has to
        /// reach the same optional parameters a user would open by hand, and a wire cannot
        /// be attached to a parameter that is not on the capsule.
        /// </summary>
        public void RevealInput(string name) => RevealParameter(GH_ParameterSide.Input, name);

        /// <summary>Disclose a collapsed output by name. See <see cref="RevealInput"/>.</summary>
        public void RevealOutput(string name) => RevealParameter(GH_ParameterSide.Output, name);

        // ---- Bulk reveal / collapse ---------------------------------------

        private static readonly GH_ParameterSide[] Sides =
            { GH_ParameterSide.Input, GH_ParameterSide.Output };

        private bool AllParametersVisible()
        {
            foreach (var side in Sides)
            {
                var live = Live(side);
                foreach (var slot in Slots(side))
                    if (!IsLive(live, slot.Name))
                        return false;
            }
            return true;
        }

        private bool AllParametersUsed()
        {
            foreach (var side in Sides)
            {
                var live = Live(side);
                for (var i = 0; i < live.Count; i++)
                    if (!IsUsed(side, live[i]) && CanRemoveParameter(side, i))
                        return false;
            }
            return true;
        }

        private void ShowAllParameters(object sender, EventArgs e)
        {
            RecordUndoEvent("Show all parameters");

            var added = false;
            foreach (var side in Sides)
            {
                for (var index = 0; index <= Live(side).Count; index++)
                {
                    while (CanInsertParameter(side, index))
                    {
                        var param = CreateParameter(side, index);
                        if (param == null) break;
                        added |= Register(side, param, index);
                    }
                }
            }

            Params.OnParametersChanged();
            if (added)
            {
                VariableParameterMaintenance();
                ExpireSolution(true);
            }
            else OnDisplayExpired(false);
        }

        private void HideUnconnectedParameters(object sender, EventArgs e)
        {
            RecordUndoEvent("Hide unconnected parameters");

            var removed = false;
            foreach (var side in Sides)
            {
                var index = 0;
                foreach (var param in Live(side).ToArray())
                {
                    if (IsUsed(side, param) || !CanRemoveParameter(side, index))
                        index++;
                    else
                        removed |= Unregister(side, param);
                }
            }

            Params.OnParametersChanged();
            if (removed)
            {
                VariableParameterMaintenance();
                ExpireSolution(true);
            }
            else OnDisplayExpired(false);
        }

        // ---- Right-click menu ---------------------------------------------

        public override void AppendAdditionalMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalMenuItems(menu);

            var secondaryInputs = Inputs.Defs.Where(d => !d.IsPrimary).ToList();
            var secondaryOutputs = Outputs.Defs.Where(d => !d.IsPrimary).ToList();
            if (secondaryInputs.Count == 0 && secondaryOutputs.Count == 0) return;

            Menu_AppendSeparator(menu);

            // The zippers reveal in order; this list is how you reach one parameter out of
            // the middle without unpacking everything above it.
            AppendDisclosureMenu(menu, "Inputs", GH_ParameterSide.Input, secondaryInputs.Select(d => d.Name));
            AppendDisclosureMenu(menu, "Outputs", GH_ParameterSide.Output, secondaryOutputs.Select(d => d.Name));

            Menu_AppendSeparator(menu);
            Menu_AppendItem(menu, "Show all parameters", ShowAllParameters, !AllParametersVisible(), false);
            Menu_AppendItem(menu, "Hide unconnected parameters", HideUnconnectedParameters, !AllParametersUsed(), false);
        }

        private void AppendDisclosureMenu(ToolStripDropDown menu, string caption,
            GH_ParameterSide side, IEnumerable<string> names)
        {
            var list = names.ToList();
            if (list.Count == 0) return;

            var root = Menu_AppendItem(menu, caption);
            var live = Live(side);

            foreach (var name in list)
            {
                var captured = name;
                Menu_AppendItem(root.DropDown, name,
                    (s, e) => ToggleParameter(side, captured), true, IsLive(live, name));
            }
        }

        // ---- IGH_VariableParameterComponent -------------------------------

        public bool CanInsertParameter(GH_ParameterSide side, int index)
            => HiddenSlotInGap(side, index) >= 0;

        public IGH_Param CreateParameter(GH_ParameterSide side, int index)
        {
            var slot = HiddenSlotInGap(side, index);
            return slot < 0 ? null : Slots(side)[slot].Factory();
        }

        public bool CanRemoveParameter(GH_ParameterSide side, int index)
        {
            var live = Live(side);
            if (index < 0 || index >= live.Count) return false;

            var slots = Slots(side);
            if (slots.Count == 0) return false;

            // A param this version no longer declares is left over from an older file and
            // should always be removable. Primary params are the fixed spine of the
            // component and stay put.
            var slot = SlotOf(slots, live[index]);
            return slot < 0 || !slots[slot].IsPrimary;
        }

        public bool DestroyParameter(GH_ParameterSide side, int index)
            => CanRemoveParameter(side, index);

        public void VariableParameterMaintenance()
        {
            // Walk live params (not only IndexOf*Param by declared Name). ZUI-revealed
            // optional inputs are the ones Draw Full Names most often leaves stuck on the
            // short nick, and a prior full-name rewrite can leave Name/NickName swapped
            // relative to the declaration.
            foreach (var p in Params.Input)
            {
                var def = FindInputDef(p);
                if (def == null) continue;
                p.Name = def.Name;
                p.NickName = AeroInputs.DisplayNickName(def.Name, def.NickName);
                p.Description = def.Description;
                p.Access = def.Access;
                p.Optional = true;
            }

            foreach (var p in Params.Output)
            {
                var def = FindOutputDef(p);
                if (def == null) continue;
                p.Name = def.Name;
                p.NickName = AeroInputs.DisplayNickName(def.Name, def.NickName);
                p.Description = def.Description;
                p.Access = def.Access;
            }
        }

        private AeroInputDef FindInputDef(IGH_Param param)
        {
            if (param == null) return null;
            foreach (var def in Inputs.Defs)
                if (ParamMatches(def.Name, def.NickName, param))
                    return def;
            return null;
        }

        private AeroOutputDef FindOutputDef(IGH_Param param)
        {
            if (param == null) return null;
            foreach (var def in Outputs.Defs)
                if (ParamMatches(def.Name, def.NickName, param))
                    return def;
            return null;
        }

        private static bool ParamMatches(string name, string nick, IGH_Param param)
            => string.Equals(name, param.Name, StringComparison.Ordinal)
               || string.Equals(nick, param.NickName, StringComparison.Ordinal)
               || string.Equals(name, param.NickName, StringComparison.Ordinal)
               || string.Equals(nick, param.Name, StringComparison.Ordinal);

        // ---- Serialization -------------------------------------------------

        public override bool Read(GH_IReader reader)
        {
            var ok = base.Read(reader);

            // base.Read restores the parameter list verbatim, which is exactly the record
            // of what the user had revealed. It can still disagree with what this build
            // declares -- a param was added, removed or renamed since the file was saved --
            // so bring the two back in line.
            Reconcile();

            return ok;
        }

        /// <summary>
        /// Reconcile the restored parameter list against the current declaration: drop
        /// params this version no longer knows about, and restore any missing Primary one.
        /// A missing secondary param is not drift, it is the user leaving it collapsed.
        /// </summary>
        private void Reconcile()
        {
            // A component that overrides RegisterOutputParams declares nothing here, and an
            // empty declaration must not be read as "remove every output".
            if (Inputs.Defs.Count > 0) ReconcileSide(GH_ParameterSide.Input);
            if (Outputs.Defs.Count > 0) ReconcileSide(GH_ParameterSide.Output);

            Params.OnParametersChanged();
            VariableParameterMaintenance();
        }

        private void ReconcileSide(GH_ParameterSide side)
        {
            var slots = Slots(side);

            // Renames first: a wired param still carrying an old name becomes the new
            // declaration in place, so the wire survives without a duplicate Primary slot.
            MigrateFormerNames(side, slots);

            // Wired params are never dropped: silently cutting a user's wire is worse than
            // leaving a stale parameter on the capsule.
            foreach (var param in Live(side).ToList())
                if (SlotOf(slots, param) < 0 && !IsUsed(side, param))
                    Unregister(side, param);

            for (var slot = 0; slot < slots.Count; slot++)
            {
                if (!slots[slot].IsPrimary) continue;
                if (IsLive(Live(side), slots[slot].Name)) continue;
                Register(side, slots[slot].Factory(), InsertionIndex(side, slot));
            }
        }

        private void MigrateFormerNames(GH_ParameterSide side, List<SlotDef> slots)
        {
            var live = Live(side);
            for (var s = 0; s < slots.Count; s++)
            {
                var slot = slots[s];
                if (slot.FormerNames == null || slot.FormerNames.Length == 0) continue;
                if (IsLive(live, slot.Name)) continue;

                for (var i = 0; i < live.Count; i++)
                {
                    var param = live[i];
                    var matched = false;
                    for (var f = 0; f < slot.FormerNames.Length; f++)
                    {
                        if (string.Equals(param.Name, slot.FormerNames[f], StringComparison.Ordinal))
                        {
                            matched = true;
                            break;
                        }
                    }

                    if (!matched) continue;

                    param.Name = slot.Name;
                    param.NickName = side == GH_ParameterSide.Input
                        ? Inputs.Defs[s].NickName
                        : param.NickName;
                    param.Description = side == GH_ParameterSide.Input
                        ? Inputs.Defs[s].Description
                        : param.Description;
                    break;
                }
            }
        }

        // ---- Capsule disclosure buttons -------------------------------------

        public override void CreateAttributes() => Attributes = new AeroZuiAttributes(this);

        /// <summary>
        /// Adds the two round bulk-disclosure buttons above and below the capsule, on top of
        /// the per-parameter "+"/"-" zippers Grasshopper draws by itself.
        /// </summary>
        private sealed class AeroZuiAttributes : GH_ComponentAttributes
        {
            private const int ZoomLevel = 5;

            // Rest radius matches the radius Grasshopper draws its own insert/remove
            // zippers at, so the two sets of controls read as one family. Hovering grows
            // the button and adds a ring, which is the only affordance saying it is a
            // button rather than decoration.
            private const float RadiusRest = 1.5F;
            private const float RadiusHover = 2.25F;

            private PointF _expandCentre;
            private PointF _collapseCentre;
            private bool _hoverExpand;
            private bool _hoverCollapse;

            public AeroZuiAttributes(AeroComponentBase owner) : base(owner) { }

            private new AeroComponentBase Owner => (AeroComponentBase)base.Owner;

            protected override void Layout()
            {
                base.Layout();

                var midX = ContentBox.X + ContentBox.Width * 0.5f;
                _collapseCentre = new PointF(midX, ContentBox.Y);
                _expandCentre = new PointF(midX, ContentBox.Y + ContentBox.Height);
            }

            private static RectangleF Circle(PointF centre, float radius)
                => new RectangleF(centre.X - radius, centre.Y - radius, 2 * radius, 2 * radius);

            protected override void Render(GH_Canvas canvas, Graphics graphics, GH_CanvasChannel channel)
            {
                base.Render(canvas, graphics, channel);

                // Overlay, not Objects: the Objects channel is still being painted by other
                // capsules and by this component's own parameter graphics, which bury a
                // button drawn on the capsule edge once you are zoomed in far enough.
                if (channel != GH_CanvasChannel.Overlay) return;

                var alpha = GH_Canvas.ZoomFadeHigh;
                if (alpha < ZoomLevel) return;

                if (ExpandShown)
                    RenderChevron(graphics, _expandCentre, alpha, down: true, hover: _hoverExpand);

                if (CollapseShown)
                    RenderChevron(graphics, _collapseCentre, alpha, down: false, hover: _hoverCollapse);
            }

            // ---- Hover -----------------------------------------------------

            private bool HitExpand(PointF pt)
                => ExpandShown && Circle(_expandCentre, RadiusHover).Contains(pt);

            private bool HitCollapse(PointF pt)
                => CollapseShown && Circle(_collapseCentre, RadiusHover).Contains(pt);

            public override GH_ObjectResponse RespondToMouseMove(GH_Canvas sender, GH_CanvasMouseEvent e)
            {
                var zoomed = GH_Canvas.ZoomFadeHigh >= ZoomLevel;
                var expand = zoomed && HitExpand(e.CanvasLocation);
                var collapse = zoomed && HitCollapse(e.CanvasLocation);

                if (expand != _hoverExpand || collapse != _hoverCollapse)
                {
                    _hoverExpand = expand;
                    _hoverCollapse = collapse;

                    // Nothing else invalidates on a bare mouse move, so without this the
                    // button would only change size the next time something else repainted.
                    sender.Invalidate();
                }

                return base.RespondToMouseMove(sender, e);
            }

            // The canvas stops sending moves once the cursor leaves the component, which
            // would otherwise leave the button stuck in its hovered state.
            public override void ExpireLayout()
            {
                _hoverExpand = false;
                _hoverCollapse = false;
                base.ExpireLayout();
            }

            // A button that is not drawn must not be clickable. The collapse circle sits on
            // the top edge of the capsule, which is also where people grab to drag the
            // component, so an invisible hit target there quietly eats parameters.
            private bool ExpandShown => !Owner.AllParametersVisible();

            private bool CollapseShown => !Owner.AllParametersUsed();

            private static void RenderChevron(Graphics graphics, PointF centre, int alpha, bool down, bool hover)
            {
                var bounds = Circle(centre, hover ? RadiusHover : RadiusRest);

                var fill = down ? Color.Black : Color.White;
                var symbol = down ? Color.White : Color.Black;

                if (hover)
                {
                    using (var halo = new Pen(Color.FromArgb(alpha, 255, 160, 40), 0.45F))
                        graphics.DrawEllipse(halo, Circle(centre, RadiusHover + 0.5F));
                }

                using (var brush = new SolidBrush(Color.FromArgb(alpha, fill)))
                    graphics.FillEllipse(brush, bounds);

                using (var edge = new Pen(Color.FromArgb(alpha, Color.Black), 0.5F))
                    graphics.DrawEllipse(edge, bounds);

                var radius = bounds.Width * 0.5f;
                var xm = bounds.X + radius;
                var ym = bounds.Y + radius;
                // Sized to carry the same visual weight as the glyph inside Grasshopper's
                // own zippers, which leaves noticeably more padding than a chevron drawn
                // to fill its circle.
                var w = radius * 0.52f;
                var h = radius * 0.26f;

                using (var pen = new Pen(Color.FromArgb(alpha, symbol), radius * 0.26f))
                {
                    graphics.DrawLines(pen, new[]
                    {
                        new PointF(xm - w, down ? ym - h : ym + h),
                        new PointF(xm, down ? ym + h : ym - h),
                        new PointF(xm + w, down ? ym - h : ym + h),
                    });
                }
            }

            public override GH_ObjectResponse RespondToMouseDown(GH_Canvas sender, GH_CanvasMouseEvent e)
            {
                if (e.Button == MouseButtons.Left && GH_Canvas.ZoomFadeHigh >= ZoomLevel)
                {
                    if (HitExpand(e.CanvasLocation))
                    {
                        Owner.ShowAllParameters(sender, e);
                        return GH_ObjectResponse.Handled;
                    }

                    if (HitCollapse(e.CanvasLocation))
                    {
                        Owner.HideUnconnectedParameters(sender, e);
                        return GH_ObjectResponse.Handled;
                    }
                }

                return base.RespondToMouseDown(sender, e);
            }

            public override void SetupTooltip(PointF canvasPoint, GH_TooltipDisplayEventArgs e)
            {
                if (GH_Canvas.ZoomFadeHigh >= ZoomLevel)
                {
                    if (HitExpand(canvasPoint))
                    {
                        e.Title = "Show parameters";
                        e.Text = "Reveal every remaining input and output.";
                        return;
                    }

                    if (HitCollapse(canvasPoint))
                    {
                        e.Title = "Hide parameters";
                        e.Text = "Collapse every secondary parameter that has no wire.";
                        return;
                    }
                }

                base.SetupTooltip(canvasPoint, e);
            }
        }
    }
}
