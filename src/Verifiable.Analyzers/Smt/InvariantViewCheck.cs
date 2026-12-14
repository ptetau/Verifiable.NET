using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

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

    /// <summary>Reports each <c>[Invariant]</c> member <paramref name="ctx"/>'s type declares that reads the items of a view of memory.</summary>
    public static void Report(SymbolAnalysisContext ctx)
    {
        if (ctx.Symbol is not INamedTypeSymbol type || !VerifiableSymbolHelpers.IsProved(type))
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
                    if (ViewRead(operation, pending) is { } read)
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
        Microsoft.CodeAnalysis.CSharp.Syntax.BaseMethodDeclarationSyntax => true,
        Microsoft.CodeAnalysis.CSharp.Syntax.AccessorDeclarationSyntax accessor => accessor.Body is not null || accessor.ExpressionBody is not null,
        Microsoft.CodeAnalysis.CSharp.Syntax.ArrowExpressionClauseSyntax => true,
        Microsoft.CodeAnalysis.CSharp.Syntax.LocalFunctionStatementSyntax => true,
        _ => false,
    };

    /// <summary>The operation trees of <paramref name="method"/>'s declarations in this compilation.</summary>
    private static IEnumerable<IOperation> Bodies(Compilation compilation, IMethodSymbol method, CancellationToken cancellationToken)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            // Code that is written: an auto-property's accessor or a record's positional parameter only stores a value.
            var syntax = reference.GetSyntax(cancellationToken);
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
    /// Whether <paramref name="operation"/> reads a view's items (null when it does not), queueing the source members it
    /// calls in <paramref name="pending"/>.
    /// </summary>
    private static IOperation? ViewRead(IOperation operation, Stack<IMethodSymbol> pending)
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
        return values.FirstOrDefault(v => v?.Type is { } t && HoldsView(t, 0, NewVisitedSet()));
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

    /// <summary>Whether a value of <paramref name="type"/> is or holds a view (in a type argument or a field, at any depth).</summary>
    private static bool HoldsView(ITypeSymbol type, int depth, HashSet<ITypeSymbol> visited)
    {
        if (IsView(type))
        {
            return true;
        }

        if (depth > MaxDepth)
        {
            return true;
        }

        if (type is not INamedTypeSymbol named || !visited.Add(named) || named.SpecialType != SpecialType.None)
        {
            return false;
        }

        // A framework type's own storage (an ImmutableArray's array) is its business: only what it is given counts.
        if (Bcl.BclTrust.IsFrameworkType(named))
        {
            return named.TypeArguments.Any(a => HoldsView(a, depth + 1, visited));
        }

        return named.TypeArguments.Any(a => HoldsView(a, depth + 1, visited)) ||
            named.GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic && HoldsView(f.Type, depth + 1, visited));
    }
}
