using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Subset;

/// <summary>One construct of a method that the table puts outside the subset.</summary>
internal sealed record SubsetFinding(SyntaxNode Node, SubsetRow Row);

/// <summary>
/// Asks <see cref="SubsetTable"/> about one method: each syntax node once and each operation once, with no flow graph and
/// no solver. It returns the <c>VER101</c> findings only; the gatekeeper reports the rest of the table itself.
/// </summary>
internal static class SubsetWalk
{
    private static readonly SubsetRow NoRow = new(SubsetClass.Refused, SubsetCondition.Always,
        "the subset has no row for this construct", "Write it with constructs that are in the subset.", "VER101");

    /// <summary>The findings of <paramref name="blocks"/>, the operation blocks of <paramref name="owner"/>, in source order, one for each place.</summary>
    internal static IReadOnlyList<SubsetFinding> Findings(IEnumerable<IOperation> blocks, ISymbol owner)
    {
        var found = new Dictionary<int, SubsetFinding>();
        foreach (var block in blocks.Where(b => b.Kind != OperationKind.Attribute))
        {
            var selfCalls = new List<SyntaxNode>();
            foreach (var operation in block.DescendantsAndSelf())
            {
                Add(found, operation.Syntax, OperationRow(operation));
                if (operation is IInvocationOperation call && SymbolEqualityComparer.Default.Equals(call.TargetMethod.OriginalDefinition, owner))
                {
                    selfCalls.Add(call.Syntax);
                }
            }

            foreach (var node in block.Syntax.DescendantNodesAndSelf(n => !n.IsKind(SyntaxKind.AttributeList)))
            {
                Add(found, node, SyntaxRow(node));
            }

            if (selfCalls.Count > 0 && !block.DescendantsAndSelf().Any(IsMeasure))
            {
                Add(found, selfCalls[0], SubsetTable.RecursiveMethod);
            }
        }

        return found.Values.OrderBy(f => f.Node.SpanStart).ToList();
    }

    private static void Add(Dictionary<int, SubsetFinding> found, SyntaxNode node, SubsetRow? row)
    {
        if (row is { Id: "VER101" } && !found.ContainsKey(node.SpanStart))
        {
            found.Add(node.SpanStart, new SubsetFinding(node, row));
        }
    }

    /// <summary>The row that refuses <paramref name="operation"/> here, or null when its condition holds.</summary>
    private static SubsetRow? OperationRow(IOperation operation)
    {
        if (!SubsetTable.Operations.TryGetValue(operation.Kind.ToString(), out var row))
        {
            return NoRow;
        }

        return row.Condition switch
        {
            SubsetCondition.Constant => operation.ConstantValue.HasValue ? null : row,
            SubsetCondition.Measure => operation is ILoopOperation loop && LacksMeasure(loop) ? row : null,
            _ => row.Class == SubsetClass.Refused ? row : null,
        };
    }

    /// <summary>
    /// A node is refused by its operation; here only a kind with no row, and a refused kind for which Roslyn makes no
    /// operation of its own, are.
    /// </summary>
    private static SubsetRow? SyntaxRow(SyntaxNode node)
    {
        if (!SubsetTable.Syntax.TryGetValue(node.Kind().ToString(), out var row))
        {
            return NoRow;
        }

        return row is { Class: SubsetClass.Refused, Id: "VER101" } && node is DestructorDeclarationSyntax ? row : null;
    }

    /// <summary>
    /// A <c>while</c>, <c>do</c> or <c>for</c> loop with no <c>Spec.Decreases</c> in its body. A <c>while</c> or <c>do</c>
    /// loop with no contract at all is left to the gatekeeper, which asks for one (<c>VER005</c>).
    /// </summary>
    private static bool LacksMeasure(ILoopOperation loop)
    {
        if (loop is not (IWhileLoopOperation or IForLoopOperation) || loop.Body.DescendantsAndSelf().Any(IsMeasure))
        {
            return false;
        }

        return loop is IForLoopOperation || loop.Body.DescendantsAndSelf().Any(o => IsSpec(o, "LoopInvariant"));
    }

    private static bool IsMeasure(IOperation operation) => IsSpec(operation, "Decreases");

    private static bool IsSpec(IOperation operation, string name) =>
        operation is IInvocationOperation call && VerifiableSymbolHelpers.IsSpecCall(call.TargetMethod, name);
}
