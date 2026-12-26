using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Analyzers;

/// <summary>
/// Which types hold content that can change, and which code of a member is written: shared by the gatekeeper,
/// <c>InvariantViewCheck</c> and <see cref="RuledShape"/>, so there is one list, which the generators read too.
/// </summary>
internal static partial class StorageAnalysis
{
    /// <summary>The framework views of memory other than arrays.</summary>
    private static readonly ImmutableHashSet<string> ViewNames = ImmutableHashSet.Create(
        StringComparer.Ordinal, "System.ReadOnlyMemory<T>", "System.Memory<T>", "System.ReadOnlySpan<T>", "System.Span<T>", "System.ArraySegment<T>");

    /// <summary>A view of memory whose items code that is not proved may change.</summary>
    internal static bool IsView(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol)
        {
            return true;
        }

        return type is INamedTypeSymbol { IsGenericType: true } named && ViewNames.Contains(Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition));
    }

    public static bool IsMutableCollectionType(ITypeSymbol type, out string displayName)
    {
        if (type is IArrayTypeSymbol arr)
        {
            displayName = arr.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
            // these names is refused too, which is only stricter; .NET's own types are matched either way.
            var full = named.OriginalDefinition.ToDisplayString();
            if (full is
                "System.Collections.Generic.List<T>" or
                "System.Collections.Generic.Dictionary<TKey, TValue>" or
                "System.Collections.Generic.HashSet<T>" or
                "System.Collections.Generic.Queue<T>" or
                "System.Collections.Generic.Stack<T>" or
                "System.Collections.Generic.LinkedList<T>" or
                "System.Collections.Generic.SortedDictionary<TKey, TValue>" or
                "System.Collections.Generic.SortedList<TKey, TValue>" or
                "System.Collections.Generic.SortedSet<T>" or
                // Interfaces with mutators, buffers and views that write through (#146).
                "System.Collections.Generic.IList<T>" or
                "System.Collections.Generic.ICollection<T>" or
                "System.Collections.Generic.IDictionary<TKey, TValue>" or
                "System.Collections.Generic.ISet<T>" or
                "System.Collections.Generic.PriorityQueue<TElement, TPriority>" or
                "System.Collections.ObjectModel.Collection<T>" or
                "System.Collections.ObjectModel.ObservableCollection<T>" or
                "System.Collections.ArrayList" or
                "System.Collections.Hashtable" or
                "System.Collections.BitArray" or
                "System.Collections.Queue" or
                "System.Collections.Stack" or
                "System.Collections.SortedList" or
                "System.Collections.IList" or
                "System.Collections.IDictionary" or
                "System.Span<T>" or
                "System.Memory<T>" or
                "System.Text.StringBuilder" ||
                named.ContainingNamespace?.ToDisplayString() == "System.Collections.Concurrent")
            {
                displayName = named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                return true;
            }
        }

        displayName = string.Empty;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="type"/> holds state shared with other threads or set up on first use: <c>Lazy&lt;T&gt;</c>
    /// (runs its factory once, whenever first read), <c>ThreadLocal&lt;T&gt;</c>, <c>AsyncLocal&lt;T&gt;</c> and the other
    /// <c>System.Threading</c> and <c>System.Threading.Channels</c> types (locks, timers, signals, channels) (#146).
    /// </summary>
    public static bool IsSharedStateType(ITypeSymbol? type, out string displayName)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        if (type is INamedTypeSymbol named)
        {
            // By name, not by assembly (#250): this list refuses what it matches, so a type of another assembly that has one of
            // these names is refused too, which is only stricter; .NET's own types are matched either way.
            var ns = named.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            var full = named.OriginalDefinition.ToDisplayString();
            if (full is "System.Lazy<T>" or "System.Lazy<T, TMetadata>" ||
                ns is "System.Threading" or "System.Threading.Channels")
            {
                displayName = named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                return true;
            }
        }

        displayName = string.Empty;
        return false;
    }

    /// <summary>A pointer or function pointer (<c>int*</c>, <c>delegate*&lt;int, int&gt;</c>): memory the prover cannot follow.</summary>
    public static bool IsUnsafeType(ITypeSymbol? type) =>
        type is IPointerTypeSymbol or IFunctionPointerTypeSymbol ||
        type is IArrayTypeSymbol { ElementType: var element } && IsUnsafeType(element);

    /// <summary>Whether <paramref name="syntax"/> is code that is written: a method, an accessor with a body, an arrow clause or a local function.</summary>
    private static bool IsWrittenCode(SyntaxNode syntax) => syntax switch
    {
        BaseMethodDeclarationSyntax => true,
        AccessorDeclarationSyntax accessor => accessor.Body is not null || accessor.ExpressionBody is not null,
        ArrowExpressionClauseSyntax => true,
        LocalFunctionStatementSyntax => true,
        _ => false,
    };

    /// <summary>The operation trees of <paramref name="method"/>'s declarations in this compilation.</summary>
    internal static IEnumerable<IOperation> Bodies(Compilation compilation, IMethodSymbol method, CancellationToken cancellationToken)
    {
        foreach (var syntax in Declarations(method, cancellationToken))
        {
            // Code that is written: an auto-property's accessor or a record's positional parameter only stores a value.
            if (!IsWrittenCode(syntax) || !compilation.ContainsSyntaxTree(syntax.SyntaxTree))
            {
                continue;
            }

            if (compilation.GetSemanticModel(syntax.SyntaxTree).GetOperation(syntax, cancellationToken) is { } operation)
            {
                yield return operation;
            }
        }
    }

    /// <summary>
    /// The declarations of <paramref name="method"/>: its own, and those of the part that implements it when it is a partial
    /// method or an accessor of a partial property, where its code is written.
    /// </summary>
    internal static IEnumerable<SyntaxNode> Declarations(IMethodSymbol method, CancellationToken cancellationToken)
    {
        var parts = method.PartialImplementationPart is { } implementation ? new[] { method, implementation } : new[] { method };
        foreach (var reference in parts.SelectMany(p => p.DeclaringSyntaxReferences))
        {
            var syntax = reference.GetSyntax(cancellationToken);
            yield return syntax;
            if (syntax is AccessorDeclarationSyntax { Body: null, ExpressionBody: null } accessor &&
                accessor.Parent?.Parent is BasePropertyDeclarationSyntax property && property.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                foreach (var implemented in ImplementingAccessors(method.ContainingType, property, accessor.Kind(), cancellationToken))
                {
                    yield return implemented;
                }
            }
        }
    }

    /// <summary>The code of the accessor of kind <paramref name="kind"/> in the other declarations of the partial property <paramref name="property"/>.</summary>
    private static IEnumerable<SyntaxNode> ImplementingAccessors(INamedTypeSymbol type, BasePropertyDeclarationSyntax property, SyntaxKind kind, CancellationToken cancellationToken)
    {
        var others = type.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax(cancellationToken))
            .OfType<TypeDeclarationSyntax>()
            .SelectMany(t => t.Members.OfType<BasePropertyDeclarationSyntax>())
            .Where(p => p != property && p.Modifiers.Any(SyntaxKind.PartialKeyword) && SameProperty(p, property));
        foreach (var other in others)
        {
            if (other is PropertyDeclarationSyntax { ExpressionBody: { } arrow } && kind == SyntaxKind.GetAccessorDeclaration)
            {
                yield return arrow;
            }

            foreach (var accessor in other.AccessorList?.Accessors.Where(a => a.IsKind(kind)) ?? [])
            {
                yield return accessor;
            }
        }
    }

    private static bool SameProperty(BasePropertyDeclarationSyntax a, BasePropertyDeclarationSyntax b) => (a, b) switch
    {
        (PropertyDeclarationSyntax x, PropertyDeclarationSyntax y) => string.Equals(x.Identifier.ValueText, y.Identifier.ValueText, StringComparison.Ordinal),
        (IndexerDeclarationSyntax, IndexerDeclarationSyntax) => true,
        _ => false,
    };
}
