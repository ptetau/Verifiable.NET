using Microsoft.CodeAnalysis;

namespace Verifiable.Analyzers;

/// <summary>
/// One call the program makes when it runs an operation (#315, #316, #317): a call written in the source, or one the
/// compiler adds that is not written as a call. <see cref="Method"/> is the member that runs, or null when it cannot be
/// named because it is chosen at run time (a virtual member of a type that may have subclasses, a member of an interface or
/// a type parameter); <see cref="Shown"/> names it then. <see cref="Why"/> says what makes the call, for a diagnostic.
/// <see cref="KnownExactly"/> says that <see cref="Method"/> is the member that runs even when it is virtual: the type of
/// the object is known exactly (a struct, a sealed class, the object a <see langword="new"/> creates), or the call is through <c>base.</c>.
/// </summary>
internal readonly record struct ExecutedCall(ExecutedCallKind Kind, IMethodSymbol? Method, IOperation Site, string Shown, string Why, bool KnownExactly = false)
{
    /// <summary>
    /// A call written as one, which the gatekeeper already checks where it is written (the call, the operator, the property
    /// read). Every other kind is a call the source does not show, checked through this list.
    /// </summary>
    public bool IsWrittenCall => Kind is ExecutedCallKind.Invocation or ExecutedCallKind.Operator or ExecutedCallKind.Getter;
}
