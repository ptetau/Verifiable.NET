using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Analyzers;

/// <summary>Whether a construction runs a construction check, <c>VerifiableEntry.Built(this)</c> (#366).</summary>
internal enum ConstructionCheckRun
{
    /// <summary>No constructor it runs ends with the check.</summary>
    None,

    /// <summary>The constructor itself ends with it, and no constructor it chains into does.</summary>
    Own,

    /// <summary>A constructor it chains into ends with it, on a value the outer one has not finished.</summary>
    Chained,
}

/// <summary>
/// Which constructors of this compilation run a construction check, read from their source. The build records none that
/// ends with one as checked, so a constructor of another assembly never runs one a caller relies on. A trailing
/// <c>VerifiableEntry.Built</c> call is held to the generated check by <c>VER009</c>.
/// </summary>
internal static class ConstructionChecks
{
    private const int MaxChain = 32;

    internal static ConstructionCheckRun Of(Compilation compilation, IMethodSymbol constructor, CancellationToken cancellationToken = default)
    {
        constructor = constructor.OriginalDefinition;
        if (Chains(compilation, constructor, 0, cancellationToken))
        {
            return ConstructionCheckRun.Chained;
        }

        return EndsWithCheck(constructor) ? ConstructionCheckRun.Own : ConstructionCheckRun.None;
    }

    private static bool EndsWithCheck(IMethodSymbol constructor) =>
        constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<ConstructorDeclarationSyntax>()
            .Any(c => c.Body?.Statements.LastOrDefault() is { } last && Verifiable.Shared.LeadingContractBlock.IsTrailingConstructionCheck(last));

    /// <summary>Whether a constructor that <paramref name="constructor"/> runs first ends with the check, or chains into one that does.</summary>
    private static bool Chains(Compilation compilation, IMethodSymbol constructor, int depth, CancellationToken cancellationToken)
    {
        if (depth > MaxChain || Next(compilation, constructor, cancellationToken) is not { } next)
        {
            return false;
        }

        next = next.OriginalDefinition;
        return SymbolEqualityComparer.Default.Equals(next.ContainingAssembly, compilation.Assembly) &&
            (EndsWithCheck(next) || Chains(compilation, next, depth + 1, cancellationToken));
    }

    /// <summary>The constructor <paramref name="constructor"/> runs first: its <c>this(...)</c> or <c>base(...)</c>, or the base type's parameterless one.</summary>
    private static IMethodSymbol? Next(Compilation compilation, IMethodSymbol constructor, CancellationToken cancellationToken)
    {
        foreach (var syntax in constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)))
        {
            SyntaxNode? call = syntax switch
            {
                ConstructorDeclarationSyntax { Initializer: { } initializer } => initializer,
                TypeDeclarationSyntax declared => declared.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault(),
                _ => null,
            };
            if (call is not null)
            {
                return compilation.GetSemanticModel(call.SyntaxTree).GetSymbolInfo(call, cancellationToken).Symbol as IMethodSymbol;
            }
        }

        // A record's copy constructor copies; nothing else names no constructor without running the parameterless one.
        var type = constructor.ContainingType;
        var copies = type.IsRecord && constructor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, type);
        return copies || type.BaseType is not { SpecialType: SpecialType.None } baseType
            ? null
            : baseType.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
    }
}
