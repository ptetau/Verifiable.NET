using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// The stored members a constructor may leave at a default that breaks their type, each as its documentation ID and, where
/// that depends on the caller, <c>|</c> and the condition (<c>e</c>: closed enums; <c>a</c>: non-default arrays; <c>p:</c>: a type argument) (#366). Another
/// assembly cannot see an initializer, a private member or a constructor's body, so the library's build records this set
/// for each constructor (<see cref="Kind"/>), and a caller takes a constructor with no record as unknown.
/// </summary>
internal static class ConstructionSets
{
    /// <summary>The entry kind. Its value is <c>;</c> and then the items, separated by <c>;</c>, so it is never empty.</summary>
    internal const string Kind = "Unset";

    private static readonly ConditionalWeakTable<IAssemblySymbol, Dictionary<string, string>> Records = new();

    /// <summary>
    /// The members <paramref name="constructor"/> may leave unset, or null when that is not known. With
    /// <paramref name="own"/> false, members a type of this compilation declares are left out: they are judged where they
    /// are declared and made. A <see langword="required"/> member is left out where C# makes the caller set it.
    /// </summary>
    internal static ImmutableHashSet<string>? LeftBy(IMethodSymbol constructor, Compilation compilation, bool own, CancellationToken cancellationToken) =>
        LeftBy(constructor, compilation, own, [with(SymbolEqualityComparer.Default)], cancellationToken);

    /// <summary>The member ID of an item.</summary>
    internal static string IdOf(string item) => item.Split('|')[0];

    /// <summary><paramref name="chain"/> holds the constructors being followed: one met again is in a circle (CS0768), so not known.</summary>
    private static ImmutableHashSet<string>? LeftBy(IMethodSymbol constructor, Compilation compilation, bool own, HashSet<IMethodSymbol> chain,
        CancellationToken cancellationToken)
    {
        var definition = constructor.OriginalDefinition;
        if (IsTrusted(definition, compilation))
        {
            return ImmutableHashSet<string>.Empty;
        }

        return SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, compilation.Assembly)
            ? LeftBySource(constructor, compilation, own, chain, cancellationToken)
            : Recorded(definition);
    }

    private static ImmutableHashSet<string>? Recorded(IMethodSymbol constructor)
    {
        var records = Records.GetValue(constructor.ContainingAssembly, static assembly =>
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var arguments in CheckedCodeRules.BelievedEntries(assembly).Select(a => a.ConstructorArguments))
            {
                if (arguments[0].Value is string id && arguments[1].Value is Kind && arguments[2].Value is string value)
                {
                    found[id] = value;
                }
            }

            return found;
        });
        return constructor.GetDocumentationCommentId() is { } key && records.TryGetValue(key, out var recorded)
            ? recorded.Split([';'], StringSplitOptions.RemoveEmptyEntries).ToImmutableHashSet(StringComparer.Ordinal)
            : null;
    }

    private static ImmutableHashSet<string>? LeftBySource(IMethodSymbol constructor, Compilation compilation, bool own,
        HashSet<IMethodSymbol> chain, CancellationToken cancellationToken)
    {
        var chained = Chained(constructor, compilation, cancellationToken, out var toThis);
        if (!chain.Add(constructor) || (chained.Count == 0 && !toThis && HasUnknownBase(constructor.ContainingType, compilation)))
        {
            return null;
        }

        var left = ImmutableHashSet<string>.Empty.WithComparer(StringComparer.Ordinal);
        foreach (var first in chained)
        {
            if (LeftBy(first, compilation, own, chain, cancellationToken) is not { } before)
            {
                return null;
            }

            left = left.Union(before);
        }

        chain.Remove(constructor);
        bool Assigns(ISymbol member) => ConstructorAssignment.Assigns(constructor, member, compilation, cancellationToken);
        var assigned = Members(constructor.ContainingType).Where(Assigns).Select(Id).ToImmutableHashSet(StringComparer.Ordinal);
        left = left.Except(left.Where(item => assigned.Contains(IdOf(item))).ToList());
        if (own && !toThis)
        {
            left = left.Union(Members(constructor.ContainingType, inherited: false)
                .Where(m => !Assigns(m)).SelectMany(m => OwnUnset(constructor, m, compilation, cancellationToken)));
        }

        return StorageAnalysis.SetsRequiredMembers(constructor)
            ? left.Union(RequiredUnset(constructor, compilation, own, cancellationToken))
            : left;
    }

    /// <summary>
    /// [SetsRequiredMembers] lets the caller leave out what C# would have made it set, in its own type too, when the
    /// constructor it chains to did not have to set it. This compilation's own members are judged where they are declared.
    /// </summary>
    private static IEnumerable<string> RequiredUnset(IMethodSymbol constructor, Compilation compilation, bool own, CancellationToken cancellationToken)
    {
        bool IsLeftOut(ISymbol member) =>
            StorageAnalysis.IsRequired(member) && !StorageAnalysis.HasInitializer(member, cancellationToken) &&
            !ConstructorAssignment.Assigns(constructor, member, compilation, cancellationToken);
        bool IsJudgedHere(ISymbol member) => own || !SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, compilation.Assembly);

        return Members(constructor.ContainingType)
            .Where(m => IsJudgedHere(m) && IsLeftOut(m))
            .SelectMany(m => Item(m, m is IFieldSymbol field ? field.Type : ((IPropertySymbol)m).Type, compilation));
    }

    private static IEnumerable<string> OwnUnset(IMethodSymbol constructor, ISymbol member, Compilation compilation, CancellationToken cancellationToken)
    {
        if (StorageAnalysis.StoredType(member) is not { } type ||
            StorageAnalysis.IsRequired(member) && !StorageAnalysis.SetsRequiredMembers(constructor))
        {
            return [];
        }

        // A copy constructor runs no initializer, and neither does the compiler's constructor of a struct.
        var runsInitializers = !StorageAnalysis.IsCopyConstructor(constructor) &&
            !(constructor.IsImplicitlyDeclared && constructor.ContainingType.IsValueType);
        return runsInitializers && StorageAnalysis.HasInitializer(member, cancellationToken) ? [] : Item(member, type, compilation);
    }

    /// <summary>
    /// The member as it is recorded: nothing when no caller's settings make its default break a fact, else its ID and, when
    /// that depends on the caller, the condition. A member typed by a type parameter names it, for the argument to be judged.
    /// </summary>
    private static IEnumerable<string> Item(ISymbol member, ITypeSymbol type, Compilation compilation)
    {
        if (type is ITypeParameterSymbol { DeclaringType: { } owner } parameter && type.NullableAnnotation != NullableAnnotation.Annotated)
        {
            return [$"{Id(member)}|p:{owner.OriginalDefinition.GetDocumentationCommentId()}#{parameter.Ordinal.ToString(CultureInfo.InvariantCulture)}"];
        }

        bool Breaks(bool closedEnums, bool nonDefaultArrays) =>
            StorageAnalysis.DefaultMayBreakAFact(member, type, new CageEntrySettings(closedEnums, nonDefaultArrays));
        if (Breaks(closedEnums: false, nonDefaultArrays: false))
        {
            return [Id(member)];
        }

        var condition = (Breaks(closedEnums: true, nonDefaultArrays: false) ? "e" : string.Empty) +
            (Breaks(closedEnums: false, nonDefaultArrays: true) ? "a" : string.Empty);
        return condition.Length > 0 ? [Id(member) + "|" + condition] : [];
    }

    /// <summary>
    /// The constructors <paramref name="constructor"/> may run first: its <c>this(...)</c> or <c>base(...)</c>. A base
    /// call that is not written binds a constructor that takes no argument, or one whose parameters are all optional or
    /// <see langword="params"/>: where there are several, all are followed.
    /// </summary>
    private static List<IMethodSymbol> Chained(IMethodSymbol constructor, Compilation compilation, CancellationToken cancellationToken, out bool toThis)
    {
        toThis = false;
        var written = constructor.DeclaringSyntaxReferences.Select(r => r.GetSyntax(cancellationToken)).Select(syntax => syntax switch
        {
            ConstructorDeclarationSyntax declared => (SyntaxNode?)declared.Initializer,
            TypeDeclarationSyntax type => type.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault(),
            _ => null,
        }).FirstOrDefault(n => n is not null);
        if (written is not null && compilation.GetSemanticModel(written.SyntaxTree).GetSymbolInfo(written, cancellationToken).Symbol is IMethodSymbol named)
        {
            toThis = SymbolEqualityComparer.Default.Equals(named.ContainingType, constructor.ContainingType);
            // The compiler's constructor of a struct sets nothing, and this one still runs the initializers.
            if (toThis && named.IsImplicitlyDeclared)
            {
                toThis = false;
                return [];
            }

            return [named];
        }

        if (!HasBase(constructor.ContainingType))
        {
            return [];
        }

        var bound = constructor.ContainingType.BaseType!.InstanceConstructors
            .Where(c => c.Parameters.All(static p => p.IsOptional || p.IsParams)).ToList();
        var parameterless = bound.Where(static c => c.Parameters.IsEmpty).ToList();
        return parameterless.Count > 0 ? parameterless : bound;
    }

    private static bool HasBase(INamedTypeSymbol type) =>
        !type.IsValueType && type.BaseType is { SpecialType: not SpecialType.System_Object };

    /// <summary>A base whose constructor was not found, and is not the framework's, may leave anything.</summary>
    private static bool HasUnknownBase(INamedTypeSymbol type, Compilation compilation) =>
        HasBase(type) && !IsTrusted(type.BaseType!, compilation);

    /// <summary>A type of .NET or of the contracts library keeps its own rules.</summary>
    internal static bool IsTrusted(ISymbol symbol, Compilation compilation) =>
        CheckedCodeRules.IsContracts(symbol) ||
        TrustContext.ForBuild(compilation.Assembly, isRecorded: static (_, _) => false).Classify(symbol)
            is TrustClass.ModelledFramework or TrustClass.UnlistedDotNet;

    /// <summary>The stored members of <paramref name="type"/>, and of its bases when <paramref name="inherited"/>.</summary>
    internal static IEnumerable<ISymbol> Members(INamedTypeSymbol? type, bool inherited = true)
    {
        for (var current = type; current is not null; current = inherited ? current.BaseType : null)
        {
            foreach (var member in current.GetMembers().Where(static m =>
                m is IFieldSymbol { IsStatic: false, IsConst: false, IsImplicitlyDeclared: false } or IPropertySymbol { IsStatic: false }))
            {
                yield return member;
            }
        }
    }

    internal static string Id(ISymbol member) => member.OriginalDefinition.GetDocumentationCommentId() ?? member.Name;
}
