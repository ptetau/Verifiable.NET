using Microsoft.CodeAnalysis;
using Verifiable.Analyzers;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Shared;

internal sealed partial class TrustContext
{
    /// <summary>
    /// The context for one call of <paramref name="called"/> from <paramref name="assembly"/>, with the two facts <see cref="ForBuild"/> does not carry:
    /// <paramref name="site"/>, where the manifest's argument gates are checked (a gated member with no site is not
    /// modelled), and <paramref name="inSpecification"/>. It reads no other assembly's record, so a <c>[Verifiable]</c>
    /// member of another assembly is <see cref="TrustClass.Unrecorded"/> here.
    /// </summary>
    /// <remarks>Analyzers only: the generators do not link this file.</remarks>
    public static TrustContext ForCall(IAssemblySymbol assembly, IMethodSymbol called, IOperation? site, bool inSpecification) =>
        new(
            assembly,
            isRecorded: static (_, _) => false,
            isModelled: _ => IsModelledAt(called, site, inSpecification),
            isUnprovedTemplate: _ => VerifiableSymbolHelpers.IsUnprovedTemplateMember(called));

    private static bool IsModelledAt(IMethodSymbol called, IOperation? site, bool inSpecification) =>
        called.MethodKind == MethodKind.BuiltinOperator ||
        IsCompilerWrittenOperator(called) ||
        VerifiableSymbolHelpers.TryGetGeneratedRegexAttribute(called, out _, out _) ||
        VerifiableSymbolHelpers.IsGeneratedConstrainedMember(called) ||
        BclTrust.IsFrameworkMember(called) && BclTrust.IsTrusted(called, inSpecification ? BclUse.Spec : BclUse.Code, site);

    /// <summary>An operator the compiler wrote (a record's <c>==</c>).</summary>
    private static bool IsCompilerWrittenOperator(IMethodSymbol called) =>
        called.MethodKind is MethodKind.UserDefinedOperator or MethodKind.Conversion && called.IsImplicitlyDeclared;
}
