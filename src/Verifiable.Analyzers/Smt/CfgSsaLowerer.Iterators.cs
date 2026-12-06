using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Analyzers.Smt;

internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// True for an iterator: a method or accessor whose own body (not a lambda or local function in it) has a
    /// <c>yield return</c> or <c>yield break</c>.
    /// </summary>
    private static bool IsIterator(IMethodSymbol method) =>
        VerifiableSymbolHelpers.CodeSyntaxReferences(method).Any(r => r.GetSyntax()
            .DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<YieldStatementSyntax>()
            .Any());
}
