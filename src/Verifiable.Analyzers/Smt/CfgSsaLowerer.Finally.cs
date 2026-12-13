using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// <c>finally</c> regions: the implicit ones of <c>using</c> (statement and declaration) and of <c>foreach</c> over a
/// disposable enumerator. Explicit <c>try</c>/<c>finally</c> and <c>lock</c> are refused by the gatekeeper (VER005).
/// </summary>
/// <remarks>
/// In Roslyn's control flow graph a <c>finally</c> region has no ordinary incoming edge: every branch that leaves the
/// protected code lists the <c>finally</c> regions it runs on the way (<see cref="ControlFlowBranch.FinallyRegions"/>).
/// So each such branch runs those regions, in order, before it reaches its destination (or, for a <c>return</c>,
/// after the returned value is evaluated and before the postconditions are checked). Only normal exits are followed:
/// verified code cannot throw (<c>throw</c> is VER005, and every operation that could throw is a proof obligation),
/// so an exceptional exit is reachable only through an obligation that fails and is reported anyway.
/// </remarks>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>The graph being lowered, so a branch can find the blocks of the <c>finally</c> regions it runs.</summary>
    private ControlFlowGraph? _cfg;

    /// <summary>
    /// The state after the <c>finally</c> regions that <paramref name="branch"/> runs on its way out, taken in order;
    /// <paramref name="env"/> itself when it runs none.
    /// </summary>
    private BlockEnv ThroughFinally(ControlFlowBranch? branch, string gamma, BlockEnv env)
    {
        if (branch is null || branch.FinallyRegions.IsDefaultOrEmpty)
        {
            return env;
        }

        var current = env;
        foreach (var region in branch.FinallyRegions)
        {
            current = LowerFinallyRegion(region, gamma, current);
        }
        return current;
    }

    private BlockEnv LowerFinallyRegion(ControlFlowRegion region, string gamma, BlockEnv env)
    {
        var cfg = _cfg ?? throw new ContractLoweringException("A finally block is not supported here.");
        var blocks = new List<BasicBlock>();
        for (var i = region.FirstBlockOrdinal; i <= region.LastBlockOrdinal; i++)
        {
            blocks.Add(cfg.Blocks[i]);
        }

        // A foreach over a modelled sequence disposes its framework enumerator, which has no contract and changes
        // nothing the model tracks (the enumerator itself is modelled as a count of the items handed out).
        if (blocks.Any(b => BlockOperations(b).SelectMany(o => o.DescendantsAndSelf())
                .Any(o => o is IFlowCaptureReferenceOperation r && _enumerators.ContainsKey(r.Id))))
        {
            return env;
        }

        var incoming = blocks.ToDictionary(b => b, _ => new List<IncomingEdge>());
        incoming[blocks[0]].Add(new IncomingEdge(blocks[0], gamma, env.Clone()));
        var exits = new List<IncomingEdge>();

        void Route(BasicBlock from, ControlFlowBranch? branch, string edgeGamma, BlockEnv edgeEnv)
        {
            if (branch is null)
            {
                return;
            }
            if (branch.Semantics == ControlFlowBranchSemantics.StructuredExceptionHandling)
            {
                exits.Add(new IncomingEdge(from, edgeGamma, edgeEnv.Clone()));
                return;
            }
            if (branch.Semantics != ControlFlowBranchSemantics.Regular || branch.Destination is not { } dest ||
                dest.Ordinal <= from.Ordinal || dest.Ordinal > region.LastBlockOrdinal || !branch.FinallyRegions.IsDefaultOrEmpty)
            {
                throw new ContractLoweringException("A finally block with its own loops, returns or nested finally blocks is not supported.");
            }
            incoming[dest].Add(new IncomingEdge(from, edgeGamma, edgeEnv.Clone()));
        }

        foreach (var block in blocks)
        {
            var edges = incoming[block];
            if (edges.Count == 0)
            {
                continue;
            }

            var (blockGamma, blockEnv) = MergeIncomingEdges(edges);
            foreach (var op in block.Operations)
            {
                LowerFinallyOperation(op, blockGamma, blockEnv);
            }

            if (block.ConditionalSuccessor is { } condBranch)
            {
                string condTerm = "true", fallTerm = "true";
                if (block.BranchValue is { } bv)
                {
                    var c = LowerFinallyCondition(bv, blockGamma, blockEnv);
                    condTerm = block.ConditionKind == ControlFlowConditionKind.WhenTrue ? c.Term : $"(not {c.Term})";
                    fallTerm = block.ConditionKind == ControlFlowConditionKind.WhenTrue ? $"(not {c.Term})" : c.Term;
                }
                Route(block, condBranch, CombineAnd(blockGamma, condTerm), blockEnv);
                Route(block, block.FallThroughSuccessor, CombineAnd(blockGamma, fallTerm), blockEnv);
            }
            else
            {
                Route(block, block.FallThroughSuccessor, blockGamma, blockEnv);
            }
        }

        if (exits.Count == 0)
        {
            throw new ContractLoweringException("A finally block that never completes is not supported.");
        }

        return MergeIncomingEdges(exits).Env;
    }

    /// <summary>
    /// The branch condition of a block in a <c>finally</c> region. A <c>using</c> on a class tests the resource for
    /// null before it disposes it; the resource is compared with its type's null reference, which an object made with
    /// <c>new</c> is known to differ from.
    /// </summary>
    private SmtTypedTerm LowerFinallyCondition(IOperation condition, string gamma, BlockEnv env)
    {
        if (condition is IIsNullOperation isNull && isNull.Operand.Type is { IsReferenceType: true } refType &&
            refType.SpecialType != SpecialType.System_String && !_types.TryGetNullableInfo(refType, out _, out _, out _))
        {
            var resource = LowerExpression(isNull.Operand, gamma, env);
            return new SmtTypedTerm($"(= {resource.Term} {GetOrDeclareNullRefTerm(resource.Type)})",
                _compilation.GetSpecialType(SpecialType.System_Boolean));
        }
        return LowerExpression(condition, gamma, env);
    }

    private static IEnumerable<IOperation> BlockOperations(BasicBlock block) =>
        block.BranchValue is { } bv ? block.Operations.Append(bv) : block.Operations;

    /// <summary>
    /// One operation of a <c>finally</c> region. The compiler's <c>IDisposable.Dispose()</c> call is the call of the
    /// resource type's own <c>Dispose</c>: its preconditions are checked and its postconditions assumed, as for any
    /// call: its code must be checked, and a cycle through it needs a measure (<see cref="ExecutedCalls"/> lists it for the
    /// call graph and the gatekeeper, #317). A <c>Dispose</c> that is not verified is refused here too.
    /// </summary>
    private void LowerFinallyOperation(IOperation op, string gamma, BlockEnv env)
    {
        if (op is not IInvocationOperation { TargetMethod.Name: "Dispose", Instance: { } instance } dispose ||
            (dispose.Arguments.Length > 0 && !dispose.IsImplicit))
        {
            LowerOperation(op, gamma, env);
            return;
        }

        var receiverOp = instance;
        while (receiverOp is IConversionOperation conv)
        {
            receiverOp = conv.Operand;
        }

        var resourceType = receiverOp.Type;
        var target = dispose.TargetMethod;
        if (resourceType is not null && target.ContainingType?.SpecialType == SpecialType.System_IDisposable)
        {
            target = resourceType.FindImplementationForInterfaceMember(target) as IMethodSymbol ?? target;
        }

        if (dispose.Arguments.Length > 0)
        {
            // A pattern Dispose with (optional) parameters, as a ref struct may have: the call below passes none, so it would be
            // checked against the wrong signature. Refused, not modelled.
            throw new ContractLoweringException(
                $"The call of '{target.ContainingType?.Name}.Dispose' that the `using` makes on the way out cannot be verified: a Dispose with parameters is not modelled.");
        }

        var shown = $"{resourceType?.Name ?? target.ContainingType?.Name}.Dispose()";
        if (resourceType is null || !(resourceType.IsValueType || resourceType.IsSealed) ||
            target.ContainingType?.TypeKind == TypeKind.Interface)
        {
            throw new ContractLoweringException(
                $"The call of '{shown}' that '{dispose.Syntax}' makes on the way out cannot be verified: the resource's type must be a struct or a sealed class whose Dispose is [Verifiable].");
        }

        // Checked code only (#315): a [VerifiableCandidate] Dispose is not proved yet, so it is refused like an unverified one.
        if (target.DeclaringSyntaxReferences.Length == 0 ||
            (!VerifiableSymbolHelpers.IsProved(target) &&
             !VerifiableSymbolHelpers.HasAttribute(target, VerifiableSymbolHelpers.PureAxiomAttr)))
        {
            throw new ContractLoweringException(
                $"The call of '{shown}' that '{dispose.Syntax}' makes on the way out is not verified: make '{shown}' [Verifiable], or dispose the resource outside verified code.");
        }

        var receiver = LowerExpression(receiverOp, gamma, env);
        if (!_expandingCalls.Add(target.OriginalDefinition))
        {
            throw new ContractLoweringException($"Recursive specification expansion of '{target.Name}' is not supported.");
        }
        try
        {
            LowerHelperCall(target, receiver, Array.Empty<SmtTypedTerm>(), gamma, dispose.Syntax.GetLocation(), implementationCall: true, inlineDepth: 0);
        }
        finally
        {
            _expandingCalls.Remove(target.OriginalDefinition);
        }
    }
}
