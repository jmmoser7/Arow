using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AeroGH.Core;
using AeroGH.Core.Model;

namespace AeroGH.Engines.FluidX3D
{
    /// <summary>
    /// Which FluidX3D features a case needs, and the text of the header that switches them on.
    ///
    /// FluidX3D selects its physics at compile time: a boundary type or a turbulence model
    /// that is not <c>#define</c>d is not in the binary at all. So the feature set is part of
    /// the case, it has to be decided before anything is built, and a change to it means a
    /// different binary rather than a different input file.
    ///
    /// The header is patched rather than rewritten. It carries consistency checks and
    /// trailing includes that the rest of the source depends on, and it changes between
    /// upstream revisions; toggling the lines we care about and leaving the rest alone
    /// survives a user updating their checkout.
    /// </summary>
    internal static class FluidX3dDefinesPatcher
    {
        /// <summary>
        /// The options AeroGH takes a position on. Anything not listed keeps whatever the
        /// user's checkout had, so a locally patched tree is not silently reverted.
        /// </summary>
        public sealed class DefinesSet
        {
            private readonly SortedDictionary<string, bool> _toggles =
                new SortedDictionary<string, bool>(StringComparer.Ordinal);

            public IReadOnlyDictionary<string, bool> Toggles => _toggles;

            public DefinesSet Set(string name, bool enabled)
            {
                _toggles[name] = enabled;
                return this;
            }

            public bool IsEnabled(string name) => _toggles.TryGetValue(name, out var v) && v;

            /// <summary>The enabled features, for a component message.</summary>
            public string Describe()
            {
                var on = new List<string>();
                foreach (var kv in _toggles)
                    if (kv.Value) on.Add(kv.Key);
                return on.Count == 0 ? "(none)" : string.Join(", ", on);
            }

            public override string ToString() => Describe();
        }

        /// <summary>
        /// The feature set a case needs.
        ///
        /// <c>SUBGRID</c> is not optional at urban scale. The lattice viscosity at these cell
        /// sizes is close enough to zero that the collision operator has no dissipation left,
        /// and without a subgrid model the run either diverges or produces noise.
        /// </summary>
        public static DefinesSet Choose(CaseIntent intent)
        {
            var set = new DefinesSet()
                .Set("D3Q19", true)
                .Set("D3Q15", false)
                .Set("D3Q27", false)
                .Set("FP16S", false)
                .Set("FP16C", false)
                .Set("EQUILIBRIUM_BOUNDARIES", true)
                .Set("SUBGRID", true)
                .Set("MOVING_BOUNDARIES", false)
                .Set("SURFACE", false)
                .Set("PARTICLES", false)
                .Set("FORCE_FIELD", false)
                .Set("GRAPHICS", false)
                .Set("INTERACTIVE_GRAPHICS", false)
                .Set("INTERACTIVE_GRAPHICS_ASCII", false)
                .Set("BENCHMARK", false)

                // Buoyancy would need a transported temperature and the body force that
                // reads it, plus thermal cells for the emitter to write. None of that is
                // generated on this path, so compiling the extensions in would cost memory
                // and time for physics the setup never invokes. A buoyant case is routed to
                // OpenFOAM, and the capability notes say so.
                .Set("TEMPERATURE", false)
                .Set("VOLUME_FORCE", false);

            return set;
        }

        /// <summary>
        /// Apply a feature set to the text of <c>defines.hpp</c>, returning the patched text.
        /// Options the header does not mention are appended, so a set stays correct against
        /// a checkout that predates one of them.
        /// </summary>
        public static string Patch(string original, DefinesSet set)
        {
            var text = original ?? string.Empty;
            var newline = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";
            var appended = new List<string>();

            foreach (var kv in set.Toggles)
            {
                // The line ending is matched by lookahead rather than consumed, so a checkout
                // cloned on Windows keeps its CRLF. Consuming it would leave a lone LF in the
                // middle of a CRLF file, and not matching it at all - which is what a plain
                // "$" does against "\r\n" - would silently append every option instead of
                // toggling the ones already there.
                var pattern = new Regex(
                    @"^[ \t]*(?://+[ \t]*)?#[ \t]*define[ \t]+" + Regex.Escape(kv.Key) +
                    @"[ \t]*(?://[^\r\n]*)?[ \t]*(?=\r?$)",
                    RegexOptions.Multiline);

                var replacement = kv.Value ? "#define " + kv.Key : "//#define " + kv.Key;

                if (pattern.IsMatch(text))
                {
                    text = pattern.Replace(text, replacement);
                }
                else if (kv.Value)
                {
                    appended.Add(replacement);
                }
            }

            if (appended.Count == 0)
                return text;

            var sb = new StringBuilder(text);
            if (text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal))
                sb.Append(newline);
            sb.Append(newline);
            sb.Append("// ---- added by AeroGH: options this checkout's defines.hpp does not list ----").Append(newline);
            foreach (var line in appended)
                sb.Append(line).Append(newline);

            return sb.ToString();
        }

        /// <summary>
        /// A stable identifier for a build configuration. Two runs whose sources hash the
        /// same can share a binary, which is what makes re-running an unchanged definition
        /// cheap on an engine that would otherwise recompile every time.
        /// </summary>
        public static string Fingerprint(params string[] sources)
        {
            using (var sha = SHA256.Create())
            {
                var joined = new StringBuilder();
                foreach (var source in sources)
                    joined.Append(source ?? string.Empty).Append('\u0000');

                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(joined.ToString()));

                var sb = new StringBuilder(16);
                for (var i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));

                return sb.ToString();
            }
        }
    }
}
