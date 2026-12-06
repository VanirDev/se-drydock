#if NETFRAMEWORK
// ReSharper disable once CheckNamespace
namespace System.Runtime.CompilerServices
{
    /// <summary>Lets .NET Framework builds use records and init-only setters.</summary>
    internal static class IsExternalInit
    {
    }
}
#endif
