using Grasshopper.Kernel.Types;

namespace AeroGH.Goo
{
    /// <summary>
    /// Generic base for AeroGH value wrappers. Wraps a reference-type payload so custom
    /// CFD objects can travel through Grasshopper as first-class data. Duplication is
    /// shallow (handles/configs are treated as effectively immutable once produced).
    /// </summary>
    public abstract class AeroGoo<T> : GH_Goo<T> where T : class
    {
        protected AeroGoo() { }

        protected AeroGoo(T value)
        {
            Value = value;
        }

        public override bool IsValid => Value != null;

        public override string TypeName => "Aero" + typeof(T).Name;

        public override string TypeDescription => "AeroGH " + typeof(T).Name;

        public override IGH_Goo Duplicate() => (IGH_Goo)MemberwiseClone();

        public override string ToString()
            => Value != null ? Value.ToString() : $"Null {TypeName}";
    }
}
