using Microsoft.CodeAnalysis;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Shared;

/// <summary>The <see cref="TrustContext"/> of one call. Analyzers only: the generators do not link this file.</summary>
internal static class CallTrustContext
{
    /// <summary>
    /// The context for one call of <paramref name="called"/> from <paramref name="assembly"/>, with the two facts <see cref="TrustContext.ForBuild"/> does not carry:
    /// <paramref name="site"/>, where the manifest's argument gates are checked (a gated member with no site is not
    /// modelled), and <paramref name="inSpecification"/>. It reads no other assembly's record, so a <c>[Verifiable]</c>
    /// member of another assembly is <see cref="TrustClass.Unrecorded"/> here.
    /// </summary>
    public static TrustContext For(IAssemblySymbol assembly, IMethodSymbol called, IOperation? site, bool inSpecification) =>
        new TrustContext(
            assembly,
            isRecorded: static (_, _) => false,
            isModelled: _ => IsModelledAt(called, site, inSpecification),
            isUnprovedTemplate: _ => VerifiableSymbolHelpers.IsUnprovedTemplateMember(called));

    private static bool IsModelledAt(IMethodSymbol called, IOperation? site, bool inSpecification) =>
        IsModelledOperator(called) || IsGeneratorWritten(called) || IsListedAt(called, site, inSpecification);

    private static bool IsModelledOperator(IMethodSymbol called) =>
        called.MethodKind == MethodKind.BuiltinOperator || IsCompilerWrittenOperator(called);

    private static bool IsGeneratorWritten(IMethodSymbol called) =>
        VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(called, out _, out _) || VerifiableSymbolHelpers.IsGeneratedConstrainedMember(called);

    private static bool IsListedAt(IMethodSymbol called, IOperation? site, bool inSpecification) =>
        BclTrust.IsFrameworkMember(called) && BclTrust.IsTrusted(called, inSpecification ? BclUse.Spec : BclUse.Code, site);

    /// <summary>An operator the compiler wrote (a record's <c>==</c>).</summary>
    private static bool IsCompilerWrittenOperator(IMethodSymbol called) =>
        called.MethodKind is MethodKind.UserDefinedOperator or MethodKind.Conversion && called.IsImplicitlyDeclared;
}
