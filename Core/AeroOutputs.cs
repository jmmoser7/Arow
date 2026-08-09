using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;

namespace AeroGH.Core
{
    /// <summary>
    /// A single declared output: how to build its parameter, and whether it is shown by
    /// default (Primary) or hidden behind the right-click "Show outputs" menu (Optional).
    /// </summary>
    public sealed class AeroOutputDef
    {
        public string Name { get; set; }
        public string NickName { get; set; }
        public string Description { get; set; }
        public OutputTier Tier { get; set; } = OutputTier.Primary;
        public GH_ParamAccess Access { get; set; } = GH_ParamAccess.item;

        /// <summary>Creates a freshly-configured parameter instance for this output.</summary>
        public Func<IGH_Param> Factory { get; set; }

        public bool IsPrimary => Tier == OutputTier.Primary;
    }

    /// <summary>
    /// Fluent builder used inside <c>RegisterAeroOutputs</c>. Components that opt into
    /// collapsible outputs declare them here; the base class handles registration and the
    /// show/hide menu. Components that keep using <c>RegisterStandardOutputs</c> ignore this.
    /// </summary>
    public sealed class AeroOutputs
    {
        internal readonly List<AeroOutputDef> Defs = new List<AeroOutputDef>();

        private AeroOutputDef Add(string name, string nick, string desc, OutputTier tier,
            GH_ParamAccess access, Func<IGH_Param> baseFactory)
        {
            var def = new AeroOutputDef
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
                p.NickName = nick;
                p.Description = desc;
                p.Access = access;
                return p;
            };
            Defs.Add(def);
            return def;
        }

        public AeroOutputDef AddNumber(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Number());

        public AeroOutputDef AddInteger(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Integer());

        public AeroOutputDef AddBoolean(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Boolean());

        public AeroOutputDef AddText(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_String());

        public AeroOutputDef AddPoint(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Point());

        public AeroOutputDef AddVector(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Vector());

        public AeroOutputDef AddMesh(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_Mesh());

        public AeroOutputDef AddGeneric(string name, string nick, string desc,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, () => new Param_GenericObject());

        /// <summary>Add a custom/typed parameter (e.g. an AeroGH Param_* type) via a factory.</summary>
        public AeroOutputDef AddParam(string name, string nick, string desc, Func<IGH_Param> factory,
            OutputTier tier = OutputTier.Primary, GH_ParamAccess access = GH_ParamAccess.item)
            => Add(name, nick, desc, tier, access, factory);
    }
}
