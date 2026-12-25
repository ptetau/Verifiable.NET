using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Verifiable.Shared;

/// <summary>Where a <c>Spec.*</c> call sits relative to its member's leading contract block.</summary>
internal enum ContractPlacement
{
    /// <summary>In the leading contract block, or the whole expression body.</summary>
    Leading,

    /// <summary>A top-level statement, but after a statement that is not a <c>Spec.*</c> call.</summary>
    AfterStatement,

    /// <summary>Nested inside an <c>if</c>, loop, <c>switch</c>, <c>try</c> or other statement.</summary>
    Nested,

    /// <summary>Inside a lambda or anonymous method.</summary>
    InLambda,

    /// <summary>Inside a local function.</summary>
    InLocalFunction,

    /// <summary>Somewhere that has no contract block, such as a top-level program or a field initializer.</summary>
    NoContractBlock,
}

/// <summary>
/// The leading contract block of a method, constructor, operator or accessor: its top-level statements before
/// the first statement that is not a <c>Spec.*</c> call. A <c>Spec.Requires</c> / <c>Spec.RequiresWhen</c> is a
/// precondition only if it is in this block. <c>Spec.Ensures</c> and <c>Spec.Requires</c> may come in any order
/// inside it. An expression-bodied member whose body is one <c>Spec.*</c> call counts as a block of one. The member's
/// entry guard (<c>VerifiableEntry.Member(...)</c>, #323), when it is the first statement, is not part of the block and does
/// not end it: it checks the facts the proof assumes before the preconditions are checked.
/// </summary>
/// <remarks>
/// This one file is compiled into both Verifiable.Analyzers and Verifiable.Generators, so the prover, the
/// <c>[InboundPort]</c> runtime gate and the cross-assembly contract export all agree on which preconditions count.
/// Callers pass the <c>isSpecCall</c> test: a semantic check where a model is at hand, a syntactic one otherwise.
/// </remarks>
internal static class LeadingContractBlock
{
    /// <summary>The <c>Spec.*</c> calls in <paramref name="member"/>'s leading contract block, in source order.</summary>
    public static List<InvocationExpressionSyntax> GetLeadingSpecCalls(
        SyntaxNode member,
        Func<InvocationExpressionSyntax, bool> isSpecCall)
    {
        var result = new List<InvocationExpressionSyntax>();
        var (body, expressionBody) = GetBodies(member);

        if (expressionBody is InvocationExpressionSyntax arrowCall && isSpecCall(arrowCall))
        {
            result.Add(arrowCall);
        }

        if (body is not null)
        {
            foreach (var stmt in StatementsAfterEntryGuard(body))
            {
                if (!IsSpecStatement(stmt, isSpecCall, out var call))
                {
                    break;
                }
                result.Add(call!);
            }
        }

        return result;
    }

    /// <summary>
    /// Says where <paramref name="call"/> sits. For <see cref="ContractPlacement.AfterStatement"/> and
    /// <see cref="ContractPlacement.Nested"/>, <paramref name="culprit"/> is the top-level statement that ends the
    /// block or contains the call.
    /// </summary>
    public static ContractPlacement Classify(
        InvocationExpressionSyntax call,
        Func<InvocationExpressionSyntax, bool> isSpecCall,
        out StatementSyntax? culprit)
    {
        culprit = null;
        SyntaxNode? owner = null;
        for (var node = call.Parent; node is not null; node = node.Parent)
        {
            if (node is AnonymousFunctionExpressionSyntax)
            {
                return ContractPlacement.InLambda;
            }

            if (node is LocalFunctionStatementSyntax)
            {
                return ContractPlacement.InLocalFunction;
            }

            if (node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax)
            {
                owner = node;
                break;
            }

            if (node is MemberDeclarationSyntax or GlobalStatementSyntax)
            {
                return ContractPlacement.NoContractBlock;
            }
        }

        if (owner is null)
        {
            return ContractPlacement.NoContractBlock;
        }

        var (body, expressionBody) = GetBodies(owner);
        if (expressionBody == call)
        {
            return ContractPlacement.Leading;
        }

        if (body is null)
        {
            return ContractPlacement.Nested;
        }

        StatementSyntax? topLevel = null;
        foreach (var stmt in body.Statements)
        {
            if (stmt.Span.Contains(call.Span))
            {
                topLevel = stmt;
                break;
            }
        }

        if (topLevel is null)
        {
            return ContractPlacement.Nested;
        }

        if (topLevel is not ExpressionStatementSyntax { Expression: var expr } || expr != call)
        {
            culprit = topLevel;
            return ContractPlacement.Nested;
        }

        foreach (var stmt in StatementsAfterEntryGuard(body))
        {
            if (stmt == topLevel)
            {
                return ContractPlacement.Leading;
            }

            if (!IsSpecStatement(stmt, isSpecCall, out _))
            {
                culprit = stmt;
                return ContractPlacement.AfterStatement;
            }
        }

        return ContractPlacement.Leading;
    }

    /// <summary>The name of the class that holds a type's entry guards (#323).</summary>
    public const string EntryGuardClass = "VerifiableEntry";

    /// <summary>
    /// Whether <paramref name="invocation"/> has the shape of an entry guard call, <c>VerifiableEntry.Name(...)</c> (#323).
    /// The shape only: the analyzers check that it binds to the guard generated for its member.
    /// </summary>
    public static bool IsEntryGuardCallShape(InvocationExpressionSyntax invocation) =>
        invocation.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: EntryGuardClass } };

    /// <summary>Whether <paramref name="statement"/> is a call shaped like an entry guard call, as a statement of its own.</summary>
    public static bool IsEntryGuardStatement(StatementSyntax statement) =>
        statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation } && IsEntryGuardCallShape(invocation);

    /// <summary>The entry guard call that is the first statement of <paramref name="body"/>, or null.</summary>
    public static ExpressionStatementSyntax? LeadingEntryGuard(BlockSyntax body) =>
        body.Statements.Count > 0 && IsEntryGuardStatement(body.Statements[0]) ? (ExpressionStatementSyntax)body.Statements[0] : null;

    /// <summary>
    /// Whether <paramref name="invocation"/> is the leading entry guard call of a member: the first statement of the block body
    /// of a method, constructor, operator or accessor (not of a local function or a lambda). The shape and place only.
    /// </summary>
    public static bool IsMemberLeadingEntryGuard(InvocationExpressionSyntax invocation) =>
        invocation.Parent is ExpressionStatementSyntax statement &&
        statement.Parent is BlockSyntax { Parent: BaseMethodDeclarationSyntax or AccessorDeclarationSyntax } block &&
        LeadingEntryGuard(block) == statement;

    /// <summary>
    /// Whether <paramref name="statement"/> is shaped like the construction check of a constructor (#366): a call of
    /// <c>VerifiableEntry.Built</c> as its last statement. <c>VER009</c> holds such a call to the generated check.
    /// </summary>
    public static bool IsTrailingConstructionCheck(StatementSyntax statement) =>
        statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Built" } } invocation } &&
        IsEntryGuardCallShape(invocation) &&
        statement.Parent is BlockSyntax { Parent: ConstructorDeclarationSyntax } block && block.Statements.Last() == statement;

    /// <summary>
    /// The statements of <paramref name="body"/> but its leading entry guard call and a constructor's trailing construction
    /// check, neither of which changes anything.
    /// </summary>
    public static IEnumerable<StatementSyntax> StatementsAfterEntryGuard(BlockSyntax body)
    {
        for (var i = LeadingEntryGuard(body) is null ? 0 : 1; i < body.Statements.Count; i++)
        {
            if (!IsTrailingConstructionCheck(body.Statements[i]))
            {
                yield return body.Statements[i];
            }
        }
    }

    /// <summary>The statements of <paramref name="body"/> after its leading entry guard call, or null when there is no body.</summary>
    public static List<StatementSyntax>? StatementsAfterEntryGuardOrNull(BlockSyntax? body) =>
        body is null ? null : StatementsAfterEntryGuard(body).ToList();

    /// <summary>Whether <paramref name="body"/> is a block with no statement but its leading entry guard call, if it has one.</summary>
    public static bool IsEmptyAfterEntryGuard(BlockSyntax? body) =>
        body is not null && !StatementsAfterEntryGuard(body).Any();

    private static bool IsSpecStatement(
        StatementSyntax stmt,
        Func<InvocationExpressionSyntax, bool> isSpecCall,
        out InvocationExpressionSyntax? call)
    {
        if (stmt is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax inv } && isSpecCall(inv))
        {
            call = inv;
            return true;
        }

        call = null;
        return false;
    }

    private static (BlockSyntax? Body, ExpressionSyntax? ExpressionBody) GetBodies(SyntaxNode member) => member switch
    {
        BaseMethodDeclarationSyntax m => (m.Body, m.ExpressionBody?.Expression),
        AccessorDeclarationSyntax a => (a.Body, a.ExpressionBody?.Expression),
        LocalFunctionStatementSyntax f => (f.Body, f.ExpressionBody?.Expression),
        _ => (null, null),
    };
}
