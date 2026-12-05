#if !NET9_0_OR_GREATER
namespace System.Runtime.CompilerServices;

/// <summary>
/// The compiler's overload-resolution priority attribute, which net8.0 does not define. C# 13 compilers honour it by name,
/// so a net8.0 build of this assembly still ranks the double and float overloads of <c>Spec.Sum</c> below the others.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
internal sealed class OverloadResolutionPriorityAttribute(int priority) : Attribute
{
    public int Priority { get; } = priority;
}
#endif
