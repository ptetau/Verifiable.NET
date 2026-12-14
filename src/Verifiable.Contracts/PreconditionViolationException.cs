using System;

namespace Verifiable.Contracts;

/// <summary>
/// Thrown at run time when a <see cref="Spec.Requires"/> or <see cref="Spec.RequiresWhen"/> precondition does not hold, or
/// when a fact a proved member assumes where it starts does not (a parameter that is null, a <c>[TypeAlias]</c> value that
/// breaks its <c>IsValid</c>, ...: its generated entry guard checks them, <see cref="EntryCheck"/>), in a build with
/// <c>&lt;VerifiableRuntimeBoundaryChecks&gt;true&lt;/VerifiableRuntimeBoundaryChecks&gt;</c>.
/// </summary>
/// <remarks>
/// Verified callers are proved to meet every precondition, so this is thrown only when code that is not verified (the
/// imperative shell, another assembly, reflection) calls a method with input its contract rules out. Without the
/// property the precondition calls are removed by the compiler, as before, and nothing is checked at run time.
/// </remarks>
public sealed class PreconditionViolationException : ArgumentException
{
    /// <summary>Creates the exception for a precondition that does not hold.</summary>
    /// <param name="because">The precondition's <c>because</c> text, if any.</param>
    /// <param name="clause">The precondition's spec clause ID, if any.</param>
    public PreconditionViolationException(string? because, string? clause)
        : base(Describe(because, clause))
    {
        Because = because;
        Clause = clause;
    }

    /// <summary>Creates the exception for a precondition whose check threw <paramref name="innerException"/>.</summary>
    /// <param name="because">The precondition's <c>because</c> text, if any.</param>
    /// <param name="clause">The precondition's spec clause ID, if any.</param>
    /// <param name="innerException">What the check threw.</param>
    public PreconditionViolationException(string? because, string? clause, Exception? innerException)
        : base(Describe(because, clause), innerException)
    {
        Because = because;
        Clause = clause;
    }

    /// <summary>The precondition's <c>because</c> text, if it has one.</summary>
    public string? Because { get; }

    /// <summary>The spec clause ID the precondition came from, if it has one.</summary>
    public string? Clause { get; }

    private static string Describe(string? because, string? clause)
    {
        var what = string.IsNullOrWhiteSpace(because) ? "A precondition does not hold" : "A precondition does not hold: " + because;
        var where = string.IsNullOrWhiteSpace(clause) || clause == Spec.Technical ? string.Empty : " (clause " + clause + ")";
        return what + where +
               ". The method's proof assumes it, so the caller, which is not verified, passed input the contract rules out. " +
               "(Checked at run time because VerifiableRuntimeBoundaryChecks is on.)";
    }
}
