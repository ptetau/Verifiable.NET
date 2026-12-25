using System;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Shared;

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
/// Which constructors run a construction check. A constructor of this compilation is read from its source; one of another
/// assembly from the <see cref="Kind"/> entry its build recorded. The analyzers and the contract metadata generator share
/// this. A trailing <c>VerifiableEntry.Built</c> call is held to the generated check by <c>VER009</c>.
/// </summary>
internal static class ConstructionChecks
{
    /// <summary>
    /// The entry of a constructor that runs a construction check. Its <c>Field</c> names what the check reads,
    /// <c>parts|rules</c>; <c>NotExported</c> is set when it chains into the check, which no caller can prove.
    /// </summary>
    internal const string Kind = "Builds";

    private const int MaxChain = 32;

    internal static ConstructionCheckRun Of(Compilation compilation, IMethodSymbol constructor, CancellationToken cancellationToken = default)
    {
        constructor = constructor.OriginalDefinition;
        if (IsForeign(compilation, constructor))
        {
            return Recorded(constructor) is not { } entry ? ConstructionCheckRun.None
                : entry.NamedArguments.Any(a => string.Equals(a.Key, "NotExported", StringComparison.Ordinal)) ? ConstructionCheckRun.Chained
                : ConstructionCheckRun.Own;
        }

        if (Chains(compilation, constructor, 0, cancellationToken))
        {
            return ConstructionCheckRun.Chained;
        }

        return EndsWithCheck(constructor) ? ConstructionCheckRun.Own : ConstructionCheckRun.None;
    }

    /// <summary>The entry another assembly's build recorded of <paramref name="constructor"/>, or null.</summary>
    internal static AttributeData? Recorded(IMethodSymbol constructor) =>
        constructor.OriginalDefinition.GetDocumentationCommentId() is { } id
            ? CheckedCodeRules.BelievedEntries(constructor.ContainingAssembly).FirstOrDefault(a =>
                a.ConstructorArguments[1].Value is Kind && string.Equals(a.ConstructorArguments[0].Value as string, id, StringComparison.Ordinal))
            : null;

    private static bool IsForeign(Compilation compilation, IMethodSymbol constructor) =>
        !SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, compilation.Assembly);

    private static bool EndsWithCheck(IMethodSymbol constructor) =>
        constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<ConstructorDeclarationSyntax>()
            .Any(c => c.Body?.Statements.LastOrDefault() is { } last && LeadingContractBlock.IsTrailingConstructionCheck(last));

    /// <summary>Whether a constructor that <paramref name="constructor"/> runs first ends with the check, or chains into one that does.</summary>
    private static bool Chains(Compilation compilation, IMethodSymbol constructor, int depth, CancellationToken cancellationToken)
    {
        if (depth > MaxChain || Next(compilation, constructor, cancellationToken) is not { } next)
        {
            return false;
        }

        next = next.OriginalDefinition;
        return IsForeign(compilation, next)
            ? Recorded(next) is not null
            : EndsWithCheck(next) || Chains(compilation, next, depth + 1, cancellationToken);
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

    /// <summary>
    /// What the check of <paramref name="type"/> reads, as the entry names it: its instance fields that may have a fact
    /// (by their property's name), then its <c>[Invariant]</c> members. A reader that cannot see one of them refuses.
    /// </summary>
    internal static string Names(INamedTypeSymbol type)
    {
        var parts = new StringBuilder();
        var rules = new StringBuilder();
        for (var cur = type; cur is { SpecialType: not SpecialType.System_Object }; cur = cur.BaseType)
        {
            foreach (var member in cur.GetMembers())
            {
                if (member is IFieldSymbol { IsStatic: false, IsConst: false } field && field.Type.SpecialType == SpecialType.None)
                {
                    Append(parts, field.AssociatedSymbol?.Name ?? field.Name);
                }

                if (member.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, "InvariantAttribute", StringComparison.Ordinal)))
                {
                    Append(rules, member.Name);
                }
            }
        }

        return parts + "|" + rules;
    }

    private static void Append(StringBuilder list, string name)
    {
        if (list.Length > 0)
        {
            list.Append(',');
        }

        list.Append(name);
    }
}
