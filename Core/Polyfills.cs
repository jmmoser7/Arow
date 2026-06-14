#if NETFRAMEWORK
namespace System.Runtime.CompilerServices
{
    /// <summary>
    /// Polyfill that enables C# 9+ <c>init</c> accessors and records when targeting
    /// .NET Framework (net48). Required because the compiler emits a reference to
    /// <c>IsExternalInit</c> for init-only setters, which net48 does not ship.
    /// </summary>
    internal static class IsExternalInit { }
}
#endif
