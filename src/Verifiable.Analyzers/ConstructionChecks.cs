using System;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Analyzers;

namespace Verifiable.Shared;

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
            return RunOfRecorded(constructor);
        }

        if (RunsACheckFirst(compilation, constructor, 0, cancellationToken))
        {
            return ConstructionCheckRun.Chained;
        }

        return EndsWithCheck(constructor) ? ConstructionCheckRun.Own : ConstructionCheckRun.None;
    }

    private static ConstructionCheckRun RunOfRecorded(IMethodSymbol constructor)
    {
        if (Recorded(constructor) is not { } entry)
        {
            return ConstructionCheckRun.None;
        }

        var chained = entry.NamedArguments.Any(a => string.Equals(a.Key, "NotExported", StringComparison.Ordinal));
        return chained ? ConstructionCheckRun.Chained : ConstructionCheckRun.Own;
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

    /// <summary>
    /// Whether a constructor that <paramref name="constructor"/> may run first ends with the check, or runs one that does
    /// (<see cref="ConstructionSets.Chained"/>, which follows what C# binds). A chain too deep to follow counts as one that
    /// does. Another assembly's constructor does when its build recorded it (<see cref="Kind"/>).
    /// </summary>
    private static bool RunsACheckFirst(Compilation compilation, IMethodSymbol constructor, int depth, CancellationToken cancellationToken) =>
        depth > MaxChain ||
        ConstructionSets.Chained(constructor, compilation, cancellationToken, out _)
            .Select(next => next.OriginalDefinition)
            .Any(next => IsForeign(compilation, next)
                ? Recorded(next) is not null
                : EndsWithCheck(next) || RunsACheckFirst(compilation, next, depth + 1, cancellationToken));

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
                if (member is IFieldSymbol { IsStatic: false, IsConst: false } field && MayHaveAFact(field.Type))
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

    /// <summary>
    /// Whether <c>BuiltChecks</c> may read something of a part of this type: every type but <see langword="string"/> and a
    /// .NET value type of its own (<see langword="int"/>, <c>DateTime</c>). <c>Nullable&lt;T&gt;</c> may hold an enum or a type with a rule.
    /// </summary>
    private static bool MayHaveAFact(ITypeSymbol type) =>
        type.SpecialType != SpecialType.System_String &&
        (!type.IsValueType || type.SpecialType == SpecialType.None ||
         type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T);

    private static void Append(StringBuilder list, string name)
    {
        if (list.Length > 0)
        {
            list.Append(',');
        }

        list.Append(name);
    }
}
