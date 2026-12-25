using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Verifiable.Shared;

namespace Verifiable.Analyzers;

/// <summary>
/// The stored members a constructor may leave at a default that breaks their type, by documentation ID (#366). Another
/// assembly cannot see an initializer, a private member or a constructor's body, so the library's build records this set
/// for each constructor (<see cref="Kind"/>), and a caller takes a constructor with no record as unknown.
/// </summary>
internal static class ConstructionSets
{
    /// <summary>The entry kind. Its value is <c>;</c> and then the IDs, separated by <c>;</c>, so it is never empty.</summary>
    internal const string Kind = "Unset";

    private static readonly ConditionalWeakTable<IAssemblySymbol, Dictionary<string, string>> Records = new();

    /// <summary>
    /// The members <paramref name="constructor"/> may leave unset, or null when that is not known. With
    /// <paramref name="own"/> false, members a type of this compilation declares are left out: they are judged where they
    /// are declared and made. A <see langword="required"/> member is left out where C# makes the caller set it.
    /// </summary>
    internal static ImmutableHashSet<string>? LeftBy(IMethodSymbol constructor, Compilation compilation, bool own, CancellationToken cancellationToken)
    {
        var definition = constructor.OriginalDefinition;
        if (IsTrusted(definition, compilation))
        {
            return ImmutableHashSet<string>.Empty;
        }

        return SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, compilation.Assembly)
            ? LeftBySource(constructor, compilation, own, cancellationToken)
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

    private static ImmutableHashSet<string>? LeftBySource(IMethodSymbol constructor, Compilation compilation, bool own, CancellationToken cancellationToken)
    {
        var chained = Chained(constructor, compilation, cancellationToken, out var toThis);
        var left = chained is null ? ImmutableHashSet<string>.Empty : LeftBy(chained, compilation, own, cancellationToken);
        if (left is null || (chained is null && !toThis && HasUnknownBase(constructor.ContainingType, compilation)))
        {
            return null;
        }

        bool Assigns(ISymbol member) => ConstructorAssignment.Assigns(constructor, member, compilation, cancellationToken);
        left = left.Except(Members(constructor.ContainingType).Where(Assigns).Select(Id));
        if (own && !toThis)
        {
            left = left.Union(Members(constructor.ContainingType, inherited: false)
                .Where(m => IsOwnUnset(constructor, m, cancellationToken) && !Assigns(m)).Select(Id));
        }

        // [SetsRequiredMembers] lets the caller leave out what C# would have made it set.
        return StorageAnalysis.SetsRequiredMembers(constructor)
            ? left.Union(Members(constructor.ContainingType.BaseType)
                .Where(m => StorageAnalysis.IsRequired(m) && !StorageAnalysis.HasInitializer(m, cancellationToken) && !Assigns(m)).Select(Id))
            : left;
    }

    private static bool IsOwnUnset(IMethodSymbol constructor, ISymbol member, CancellationToken cancellationToken)
    {
        if (StorageAnalysis.StoredType(member) is not { } type || !StorageAnalysis.MayBreak(type))
        {
            return false;
        }

        if (StorageAnalysis.IsRequired(member) && !StorageAnalysis.SetsRequiredMembers(constructor))
        {
            return false;
        }

        // A copy constructor runs no initializer, and neither does the compiler's constructor of a struct.
        var runsInitializers = !StorageAnalysis.IsCopyConstructor(constructor) &&
            !(constructor.IsImplicitlyDeclared && constructor.ContainingType.IsValueType);
        return !runsInitializers || !StorageAnalysis.HasInitializer(member, cancellationToken);
    }

    /// <summary>The constructor <paramref name="constructor"/> runs first: its <c>this(...)</c> or <c>base(...)</c>.</summary>
    private static IMethodSymbol? Chained(IMethodSymbol constructor, Compilation compilation, CancellationToken cancellationToken, out bool toThis)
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
                return null;
            }

            return named;
        }

        return HasBase(constructor.ContainingType)
            ? constructor.ContainingType.BaseType!.InstanceConstructors.FirstOrDefault(c => c.Parameters.IsEmpty)
            : null;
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
