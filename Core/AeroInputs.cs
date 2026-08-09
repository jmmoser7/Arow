using System;
using System.Collections.Generic;
using System.Drawing;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Rhino.Geometry;

namespace AeroGH.Core
{
    /// <summary>
    /// A single declared input: how to build its parameter, and whether it is shown by
    /// default (Primary) or hidden behind the right-click "Show inputs" menu (Optional).
    /// </summary>
    public sealed class AeroInputDef
    {
        public string Name { get; set; }
        public string NickName { get; set; }
        public string Description { get; set; }
        public InputTier Tier { get; set; } = InputTier.Primary;
        public GH_ParamAccess Access { get; set; } = GH_ParamAccess.item;

        /// <summary>
        /// Previous names this input has been known by. On load, a wired parameter still
        /// carrying a former name is renamed in place so the wire survives the rename.
        /// </summary>
        public string[] FormerNames { get; set; }

        /// <summary>Creates a freshly-configured parameter instance for this input.</summary>
        public Func<IGH_Param> Factory { get; set; }

        public bool IsPrimary => Tier == InputTier.Primary;
    }

    /// <summary>
    /// Fluent builder used inside <c>RegisterAeroInputs</c>. Components declare inputs as
    /// Primary or Optional; the base class handles registration, the show/hide menu,
    /// nickname maintenance, and serialization. Sub-agents never write variable-parameter
    /// plumbing themselves.
    /// </summary>
    public sealed class AeroInputs
    {
        internal readonly List<AeroInputDef> Defs = new List<AeroInputDef>();

        private AeroInputDef Add(string name, string nick, string desc, InputTier tier,
            GH_ParamAccess access, Func<IGH_Param> baseFactory)
        {
            var def = new AeroInputDef
            {
                Name = name,
                NickName = nick,
                Description = desc,
                Tier = tier,
                Access = access,
            };
            def.Factory = () =>
            {
                var p = baseFactory();
                p.Name = name;
                // Grasshopper's "Draw Full Names" displays NickName, not Name. When that
                // mode is on, the nickname must carry the full title or Upstream stays "Up".
                p.NickName = DisplayNickName(name, nick);
                p.Description = desc;
                p.Access = access;
                // Every input is Optional to Grasshopper so that an unwired component stays
                // grey instead of turning red. A half-built definition is not a mistake.
                // AeroComponentBase decides what is genuinely missing at solve time.
                p.Optional = true;
                return p;
            };
            Defs.Add(def);
            return def;
        }

        // ---- Native value types --------------------------------------------

        public AeroInputDef AddNumber(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            double? defaultValue = null, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () =>
            {
                var p = new Param_Number();
                if (defaultValue.HasValue) p.SetPersistentData(defaultValue.Value);
                return p;
            });

        public AeroInputDef AddInteger(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            int? defaultValue = null, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () =>
            {
                var p = new Param_Integer();
                if (defaultValue.HasValue) p.SetPersistentData(defaultValue.Value);
                return p;
            });

        public AeroInputDef AddBoolean(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            bool? defaultValue = null, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () =>
            {
                var p = new Param_Boolean();
                if (defaultValue.HasValue) p.SetPersistentData(defaultValue.Value);
                return p;
            });

        public AeroInputDef AddText(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            string defaultValue = null, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () =>
            {
                var p = new Param_String();
                if (defaultValue != null) p.SetPersistentData(defaultValue);
                return p;
            });

        public AeroInputDef AddPoint(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Point());

        public AeroInputDef AddVector(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            Vector3d? defaultValue = null, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () =>
            {
                var p = new Param_Vector();
                if (defaultValue.HasValue) p.SetPersistentData(defaultValue.Value);
                return p;
            });

        public AeroInputDef AddPlane(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            Plane? defaultValue = null, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () =>
            {
                var p = new Param_Plane();
                if (defaultValue.HasValue) p.SetPersistentData(defaultValue.Value);
                return p;
            });

        public AeroInputDef AddBrep(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Brep());

        public AeroInputDef AddMesh(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Mesh());

        public AeroInputDef AddCurve(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Curve());

        public AeroInputDef AddSurface(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Surface());

        public AeroInputDef AddGeometry(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Geometry());

        public AeroInputDef AddColour(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Colour());

        public AeroInputDef AddGeneric(string name, string nick, string desc, InputTier tier = InputTier.Primary,
            GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_GenericObject());

        /// <summary>Add a custom/typed parameter (e.g. an AeroGH Param_* type) via a factory.</summary>
        public AeroInputDef AddParam(string name, string nick, string desc, Func<IGH_Param> factory,
            InputTier tier = InputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, factory);

        /// <summary>
        /// Canvas label for a parameter. Draw Full Names is implemented by showing
        /// <see cref="IGH_Param.NickName"/>, so the nickname has to become the full name
        /// while that mode is active.
        /// </summary>
        internal static string DisplayNickName(string name, string nick)
            => CentralSettings.CanvasFullNames ? name : nick;
    }
}
