using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Shared;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// An <c>[Invariant]</c> must not rely on the items of a view of memory (#323): a <c>ReadOnlyMemory&lt;T&gt;</c>,
/// <c>Memory&lt;T&gt;</c>, span, array or <c>ArraySegment&lt;T&gt;</c>. A value that holds one is only shallowly immutable:
/// code that is not proved may still hold the array under it and change its items after the value was checked, so an
/// invariant about them holds only until then, and every proof that assumes it of the value would rest on that. Such an
/// invariant is refused (<c>VER101</c>) with a pointer to <c>ImmutableArray&lt;T&gt;</c>, whose items cannot change. Its
/// length can be read: a view's length is fixed when it is made.
/// </summary>
/// <remarks>
/// The invariant's body is followed into the members it calls that are declared in source, to any depth; a member of
/// another assembly that is given, or called on, a value that holds a view is refused, since what it reads is not seen.
/// </remarks>
internal static class InvariantViewCheck
{
    private const int MaxDepth = 8;

    /// <summary>The framework views of memory other than arrays.</summary>
    private static readonly ImmutableHashSet<string> ViewNames = ImmutableHashSet.Create(
        StringComparer.Ordinal, "System.ReadOnlyMemory<T>", "System.Memory<T>", "System.ReadOnlySpan<T>", "System.Span<T>", "System.ArraySegment<T>");

    /// <summary>Whether this build checks <paramref name="symbol"/>, declared in its own source: it asks no other assembly's record.</summary>
    internal static bool ProvedByThisBuild(ISymbol symbol, IAssemblySymbol assembly) =>
        TrustContext.ForBuild(assembly, isRecorded: static (_, _) => false).Classify(symbol) switch
        {
            TrustClass.ProvedHere or TrustClass.NoBody => true,
            TrustClass.CompilerWritten or TrustClass.ProvedElsewhere or TrustClass.Axiom or TrustClass.ModelledFramework => false,
            TrustClass.UnlistedDotNet or TrustClass.Unrecorded or TrustClass.Unproved => false,
            var other => throw new InvalidOperationException($"Unhandled {nameof(TrustClass)} '{other}'."),
        };

    /// <summary>Reports each <c>[Invariant]</c> member <paramref name="ctx"/>'s type declares that reads the items of a view of memory.</summary>
    public static void Report(SymbolAnalysisContext ctx)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || !ProvedByThisBuild(type, ctx.Compilation.Assembly))
        {
            return;
        }

        foreach (var member in SmtTypeSystem.GetInvariantMembers(type).Where(m => SymbolEqualityComparer.Default.Equals(m.ContainingType, type)))
        {
            var body = member is IPropertySymbol property ? property.GetMethod : member as IMethodSymbol;
            if (body is null || FirstViewRead(ctx.Compilation, body, ctx.CancellationToken) is not { } read)
            {
                continue;
            }

            var location = member.Locations.FirstOrDefault(l => l.IsInSource) ?? Location.None;
            var viewType = read.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "a view of memory";
            var elm = ElmDiagnosticFormatter.Format(
                "INVARIANT OVER MUTABLE MEMORY",
                location,
                $"The `[Invariant]` `{member.Name}` of `{type.Name}` reads `{read.Syntax}`, of type `{viewType}`: the items of a view of memory that code outside the verified code can still change after the value is checked.",
                explanation: "A `ReadOnlyMemory<T>`, `Memory<T>`, span, array or `ArraySegment<T>` is a window on an array that whoever made it may still hold. Changing that array changes what the invariant reads, and every proof that assumes the invariant of a value would rest on a fact that no longer holds. Its `Length` and `IsEmpty` can be read: they are fixed when the view is made.",
                fixHint: "Store the items in an `ImmutableArray<T>` (`ImmutableArray.Create(memory.Span)` copies them), whose items cannot change, and state the invariant over that.",
                summary: $"[Invariant] {type.Name}.{member.Name} reads the items of {viewType}, which unverified code can change after the check: use ImmutableArray<T>.");
            ctx.ReportDiagnostic(Diagnostic.Create(VerifiableDescriptors.InvalidContractExpression, location, elm));
        }
    }

    /// <summary>The first read of a view's items in <paramref name="method"/>'s body or the source members it calls, or null.</summary>
    internal static IOperation? FirstViewRead(Compilation compilation, IMethodSymbol method, CancellationToken cancellationToken)
    {
        var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<IMethodSymbol>();
        pending.Push(method);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            if (!visited.Add(current.OriginalDefinition))
            {
                continue;
            }

            foreach (var body in Bodies(compilation, current.OriginalDefinition, cancellationToken))
            {
                foreach (var operation in body.DescendantsAndSelf())
                {
                    if (ViewRead(compilation, operation, pending) is { } read)
                    {
                        return read;
                    }
                }
            }
        }

        return null;
    }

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
    private static IEnumerable<IOperation> Bodies(Compilation compilation, IMethodSymbol method, CancellationToken cancellationToken)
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
    private static IEnumerable<SyntaxNode> Declarations(IMethodSymbol method, CancellationToken cancellationToken)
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

    /// <summary>
    /// Whether <paramref name="operation"/> reads a view's items (null when it does not), queueing the source members it
    /// calls in <paramref name="pending"/>.
    /// </summary>
    private static IOperation? ViewRead(Compilation compilation, IOperation operation, Stack<IMethodSymbol> pending)
    {
        if (operation.Type is { } type && IsView(type) && !IsLengthRead(operation))
        {
            return operation;
        }

        if (operation is IPropertyReferenceOperation { Instance: { Type: { } viewType } instance } && IsView(viewType) && IsLengthRead(instance))
        {
            return null;
        }

        var (callee, values) = operation switch
        {
            IInvocationOperation call => (call.TargetMethod, call.Arguments.Select(a => a.Value).Prepend(call.Instance)),
            IPropertyReferenceOperation property => (property.Property.GetMethod, property.Arguments.Select(a => a.Value).Prepend(property.Instance)),
            IObjectCreationOperation creation => (creation.Constructor, creation.Arguments.Select(a => a.Value)),
            IBinaryOperation { OperatorMethod: { } op } binary => (op, new[] { binary.LeftOperand, binary.RightOperand }),
            IUnaryOperation { OperatorMethod: { } op } unary => (op, new[] { unary.Operand }),
            IConversionOperation { OperatorMethod: { } op } conversion => (op, new[] { conversion.Operand }),
            _ => ((IMethodSymbol?)null, Enumerable.Empty<IOperation?>()),
        };
        if (callee is null)
        {
            return null;
        }

        if (callee.OriginalDefinition.DeclaringSyntaxReferences.Length > 0)
        {
            pending.Push(callee);
            return null;
        }

        // A member whose body is not seen here (another assembly, or the framework) reads what it is given unseen.
        return values.FirstOrDefault(v => v?.Type is { } t && HoldsView(compilation, t, 0, NewVisitedSet()));
    }

    /// <summary>Whether <paramref name="operation"/> is the receiver of a view's <c>Length</c>, <c>IsEmpty</c> or <c>Count</c>.</summary>
    private static bool IsLengthRead(IOperation operation) =>
        operation.Parent is IPropertyReferenceOperation { Property.Name: "Length" or "IsEmpty" or "Count" or "LongLength" } read &&
        read.Instance == operation;

    /// <summary>A view of memory whose items code that is not proved may change.</summary>
    internal static bool IsView(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol)
        {
            return true;
        }

        return type is INamedTypeSymbol { IsGenericType: true } named && ViewNames.Contains(Verifiable.Shared.CheckedCodeRules.FrameworkName(named.OriginalDefinition));
    }

    /// <summary>An empty set of the types a walk has seen.</summary>
    private static HashSet<ITypeSymbol> NewVisitedSet()
    {
        var set = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        return set;
    }

    /// <summary>
    /// Whether a value of <paramref name="type"/> is or holds a view: in a type argument (of the type or of a type it is
    /// nested in, which covers every field typed by a type parameter), or in a field of the type or of a base type, at any
    /// depth. The fields of a type of another assembly are read from its metadata with every member imported
    /// (<see cref="FullFields"/>): the compilation imports only what it may use, which leaves out the private fields a
    /// record's properties are stored in. A type whose fields cannot be read that way is taken to hold one.
    /// </summary>
    private static bool HoldsView(Compilation compilation, ITypeSymbol type, int depth, HashSet<ITypeSymbol> visited)
    {
        if (IsView(type) || depth > MaxDepth)
        {
            return true;
        }

        if (type is not INamedTypeSymbol named || !visited.Add(named) || named.SpecialType != SpecialType.None)
        {
            return false;
        }

        for (var cur = named; cur is not null && cur.SpecialType == SpecialType.None; cur = cur.BaseType)
        {
            if (TypeArgumentsHoldView(compilation, cur, depth, visited))
            {
                return true;
            }

            // A framework type's own storage (an ImmutableArray's array) is its business: only what it is given counts.
            if (DotNetIdentity.Declares(cur))
            {
                return false;
            }

            var fields = cur.OriginalDefinition.DeclaringSyntaxReferences.IsEmpty ? FullFields(compilation, cur) : cur.GetMembers().OfType<IFieldSymbol>();
            if (fields is null || fields.Any(f => !f.IsStatic && HoldsView(compilation, f.Type, depth + 1, visited)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a type argument of <paramref name="type"/>, or of a type it is nested in, is or holds a view.</summary>
    private static bool TypeArgumentsHoldView(Compilation compilation, INamedTypeSymbol type, int depth, HashSet<ITypeSymbol> visited)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            if (cur.TypeArguments.Any(a => HoldsView(compilation, a, depth + 1, visited)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The compilations with every member of metadata imported, made once for each compilation that asks.</summary>
    private static readonly ConditionalWeakTable<Compilation, Compilation> FullImports = new();

    /// <summary>
    /// The fields of the metadata type <paramref name="type"/>, private ones included, as its assembly declares them; null when
    /// they cannot be read (the type is not found in its assembly with every member imported).
    /// </summary>
    private static IEnumerable<IFieldSymbol>? FullFields(Compilation compilation, INamedTypeSymbol type)
    {
        if (compilation.Options.MetadataImportOptions == MetadataImportOptions.All)
        {
            return type.GetMembers().OfType<IFieldSymbol>();
        }

        var full = FullImports.GetValue(compilation, c => c.WithOptions(((CSharpCompilationOptions)c.Options).WithMetadataImportOptions(MetadataImportOptions.All)));
        var identity = type.ContainingAssembly?.Identity;
        foreach (var reference in full.References)
        {
            if (full.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly && assembly.Identity.Equals(identity) &&
                assembly.GetTypeByMetadataName(MetadataName(type.OriginalDefinition)) is { } declared)
            {
                return declared.GetMembers().OfType<IFieldSymbol>();
            }
        }

        return null;
    }

    /// <summary>The name <paramref name="type"/> has in metadata: <c>Namespace.Outer+Inner`1</c>.</summary>
    private static string MetadataName(INamedTypeSymbol type)
    {
        var names = new List<string>();
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.ContainingType)
        {
            names.Insert(0, cur.MetadataName);
        }

        var name = string.Join("+", names);
        return type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." + name : name;
    }
}
