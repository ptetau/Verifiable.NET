using System;

namespace Verifiable.Contracts;

/// <summary>
/// Trusts by hand a module initializer that the project cannot edit, such as one a source generator or a package adds.
/// The runtime runs a module initializer with no call, so in a project with <c>[Verifiable]</c> code one that is neither
/// <c>[Verifiable]</c> nor trusted is an error. Mark code you can edit with <see cref="PureAxiomAttribute"/> instead.
/// </summary>
/// <param name="method">The method, as <c>Namespace.Type.Method</c>.</param>
/// <param name="because">Why it is safe to trust: that it cannot throw.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class TrustedModuleInitializerAttribute(string method, string because) : Attribute
{
    /// <summary>The trusted method.</summary>
    public string Method { get; } = method;

    /// <summary>Why it is trusted.</summary>
    public string Because { get; } = because;
}
