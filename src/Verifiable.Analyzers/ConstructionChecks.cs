using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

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
        if (!SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, compilation.Assembly))
        {
            return ConstructionCheckRun.None;
        }

        if (RunsACheckFirst(compilation, constructor, 0, cancellationToken))
        {
            return ConstructionCheckRun.Chained;
        }

        return EndsWithCheck(constructor) ? ConstructionCheckRun.Own : ConstructionCheckRun.None;
    }

    private static bool EndsWithCheck(IMethodSymbol constructor) =>
        constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<ConstructorDeclarationSyntax>()
            .Any(c => c.Body?.Statements.LastOrDefault() is { } last && Verifiable.Shared.LeadingContractBlock.IsTrailingConstructionCheck(last));

    /// <summary>
    /// Whether a constructor that <paramref name="constructor"/> may run first ends with the check, or runs one that does
    /// (<see cref="ConstructionSets.Chained"/>, which follows what C# binds). A chain too deep to follow counts as one that
    /// does. Another assembly's constructor does not: its build records none that ends with the check (#366).
    /// </summary>
    private static bool RunsACheckFirst(Compilation compilation, IMethodSymbol constructor, int depth, CancellationToken cancellationToken) =>
        depth > MaxChain ||
        ConstructionSets.Chained(constructor, compilation, cancellationToken, out _)
            .Select(next => next.OriginalDefinition)
            .Where(next => SymbolEqualityComparer.Default.Equals(next.ContainingAssembly, compilation.Assembly))
            .Any(next => EndsWithCheck(next) || RunsACheckFirst(compilation, next, depth + 1, cancellationToken));
}
