using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Verifiable.Analyzers.Bcl;

namespace Verifiable.Analyzers.Smt;

// #203: list patterns ([], [var x], [var first, .. var mid, var last]) on ImmutableArray<T> and ImmutableList<T>.
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The conditions under which the part of a pattern being lowered is evaluated at all: the left side of an <c>and</c>
    /// matched, the left side of an <c>or</c> did not, the earlier clauses of a property or list pattern held. A check a
    /// part emits (an <c>ImmutableArray</c> that must not be default) holds only under them, as the compiler evaluates
    /// the part only then.
    /// </summary>
    private readonly List<string> _patternGuards = new();

    /// <summary>Lowers <paramref name="pattern"/> evaluated only when <paramref name="guard"/> holds (see <see cref="_patternGuards"/>).</summary>
    private SmtTypedTerm LowerGuardedPattern(SmtTypedTerm subject, IPatternOperation pattern, string guard, string gamma, BlockEnv env,
        bool emitObligations, int inlineDepth)
    {
        _patternGuards.Add(guard);
        try
        {
            return LowerPatternOp(subject, pattern, gamma, env, emitObligations, inlineDepth);
        }
        finally
        {
            _patternGuards.RemoveAt(_patternGuards.Count - 1);
        }
    }

    /// <summary>The path condition of a check made inside a pattern: <paramref name="gamma"/> and the pattern's guards.</summary>
    private string PatternGamma(string gamma) =>
        _patternGuards.Count == 0 ? gamma : $"(and {gamma} {string.Join(" ", _patternGuards)})";

    /// <summary>
    /// A list pattern on an <c>ImmutableArray&lt;T&gt;</c> or <c>ImmutableList&lt;T&gt;</c>. The compiler reads the length
    /// (<c>Length</c>, <c>Count</c>), then the items through the indexer (an item after the slice at <c>Length - k</c>),
    /// and the slice through <c>Slice(start, length)</c>; each must be a trusted member. It matches when the length is
    /// the number of item patterns (at least that many with a slice) and each item matches its pattern.
    /// <para>
    /// Facts checked on .NET 8 to 11: reading <c>Length</c> of a default <c>ImmutableArray</c> throws
    /// <c>NullReferenceException</c>, so a pattern that reads it is checked like a <c>Length</c> read; only <c>[..]</c>,
    /// which needs no length, matches a default array without reading it. A null <c>ImmutableList</c> matches no list
    /// pattern (the compiler tests for null first); a list whose static type says it may be null is tested, and one the
    /// annotations say is not null is trusted, as a receiver is.
    /// </para>
    /// </summary>
    private SmtTypedTerm LowerListPattern(SmtTypedTerm subject, IListPatternOperation listPattern, string gamma, BlockEnv env,
        bool emitObligations, int inlineDepth)
    {
        var boolType = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var syntax = listPattern.Syntax;
        if (!_types.TryGetSequenceInfo(subject.Type, out var seqSort, out var seqId, out var elemType, out var isImmArr))
        {
            throw new ContractLoweringException(
                $"Unsupported list pattern '{syntax}' on '{subject.Type.ToDisplayString()}': only ImmutableArray<T> and ImmutableList<T> are modelled.");
        }

        var slice = listPattern.Patterns.OfType<ISlicePatternOperation>().FirstOrDefault();
        RequireTrustedListMember(listPattern.LengthSymbol, BclModel.ImmutableSequenceProperty, syntax, "length");
        RequireTrustedListMember(listPattern.IndexerSymbol, BclModel.ImmutableIndexer, syntax, "indexer");
        var sliceRead = slice?.Pattern is { } slicePattern && slicePattern is not IDiscardPatternOperation;
        if (sliceRead)
        {
            RequireTrustedListMember(slice!.SliceSymbol, BclModel.ImmutableSequenceOperation, syntax, "slice");
        }

        var clauses = new List<string>();
        if (!isImmArr && ListSubjectMayBeNull(listPattern, subject))
        {
            clauses.Add($"(not (= {subject.Term} {GetOrDeclareNullRefTerm(subject.Type)}))");
        }
        if (listPattern.DeclaredSymbol is ILocalSymbol declared)
        {
            env.Vars[declared] = subject;
        }

        // `[..]` alone needs nothing of the list: the compiler reads no length, so it matches a default ImmutableArray too.
        if (listPattern.Patterns.Length == 1 && slice is { Pattern: null })
        {
            return new SmtTypedTerm(clauses.Count == 0 ? "true" : clauses[0], boolType);
        }

        var loc = syntax.GetLocation();
        if (isImmArr && ChecksThrowingOperations(emitObligations))
        {
            EmitSafetyObligation("CollectionBounds", $"ImmutableArray must not be default for the list pattern '{syntax}'", loc,
                PatternGamma(gamma), $"(not (seq_is_default_{seqId} {subject.Term}))",
                "A list pattern reads Length, which throws NullReferenceException on a default ImmutableArray.");
        }

        var elems = $"(seq_elems_{seqId} {subject.Term})";
        var count = $"(seq_count_{seqId} {subject.Term})";
        var itemCount = listPattern.Patterns.Length - (slice is null ? 0 : 1);
        clauses.Add(slice is null ? $"(= {count} {itemCount})" : $"(>= {count} {itemCount})");

        var sliceAt = slice is null ? -1 : listPattern.Patterns.IndexOf(slice);
        for (var i = 0; i < listPattern.Patterns.Length; i++)
        {
            var part = listPattern.Patterns[i];
            if (part is ISlicePatternOperation)
            {
                if (!sliceRead)
                {
                    continue;
                }
                // Slice(start, length): the items between those matched before and after it.
                var k = $"__ver_lsl_{++_quantifierCounter}";
                var sliceLength = $"(- {count} {itemCount})";
                var sliced = new SmtTypedTerm(
                    _types.BuildSequenceTerm(seqSort, $"(lambda (({k} Int)) (select {elems} (+ {k} {sliceAt})))", sliceLength, isImmArr,
                        identity: isImmArr ? null : NewCollectionIdentity()),
                    subject.Type);
                clauses.Add(LowerGuardedPattern(sliced, slice!.Pattern!, AllOf(clauses), gamma, env, emitObligations, inlineDepth).Term);
                continue;
            }

            // An item before the slice is at its position; one after it at Length - (its distance from the end).
            var index = sliceAt >= 0 && i > sliceAt ? $"(- {count} {listPattern.Patterns.Length - i})" : i.ToString();
            var item = new SmtTypedTerm($"(select {elems} {index})", elemType!);
            // An item the pattern reads is a real value of the item type, as one the indexer reads is.
            var inBounds = $"(and (>= {index} 0) (< {index} {count}))";
            AssumeIntegralRange(item, loc, $"(and {PatternGamma(gamma)} {inBounds})");
            EmitElementAssumptionsIfTrusted(subject, inBounds, item, loc);
            clauses.Add(LowerGuardedPattern(item, part, AllOf(clauses), gamma, env, emitObligations, inlineDepth).Term);
        }

        return new SmtTypedTerm(AllOf(clauses), boolType);
    }

    /// <summary>
    /// Whether the compiler's nullable analysis says the subject of <paramref name="listPattern"/> may be null where it is
    /// matched (its flow state, so <c>var xs = ImmutableList.Create(1)</c> is not null). A subject the analysis does not
    /// see (an item or member a subpattern reads) has its type's annotation; oblivious code may hold null.
    /// </summary>
    private bool ListSubjectMayBeNull(IListPatternOperation listPattern, SmtTypedTerm subject)
    {
        SyntaxNode node = listPattern.Syntax;
        while (node.Parent is BinaryPatternSyntax or ParenthesizedPatternSyntax or UnaryPatternSyntax)
        {
            node = node.Parent;
        }
        ExpressionSyntax? governing = node.Parent switch
        {
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax switchExpression } => switchExpression.GoverningExpression,
            IsPatternExpressionSyntax isPattern => isPattern.Expression,
            CasePatternSwitchLabelSyntax { Parent: SwitchSectionSyntax { Parent: SwitchStatementSyntax switchStatement } } => switchStatement.Expression,
            _ => null,
        };
        var model = governing is null ? null
            : listPattern.SemanticModel ?? (_compilation.ContainsSyntaxTree(governing.SyntaxTree) ? _compilation.GetSemanticModel(governing.SyntaxTree) : null);
        if (governing is not null && model is not null)
        {
            return model.GetTypeInfo(governing).Nullability.FlowState != NullableFlowState.NotNull;
        }
        return subject.Type.NullableAnnotation != NullableAnnotation.NotAnnotated;
    }

    private static string AllOf(IReadOnlyList<string> clauses) => clauses.Count switch
    {
        0 => "true",
        1 => clauses[0],
        _ => $"(and {string.Join(" ", clauses)})",
    };

    /// <summary>Refuses a list pattern whose length, indexer or slice member is not the trusted one of an immutable sequence.</summary>
    private static void RequireTrustedListMember(ISymbol? member, BclModel model, SyntaxNode syntax, string what)
    {
        if (member is null || !BclRegistry.TryResolve(member, out var entry, out _) || entry.Model != model)
        {
            throw new ContractLoweringException(
                $"Unsupported list pattern '{syntax}': its {what} member '{member?.ToDisplayString() ?? "(none)"}' is not modelled.");
        }
    }
}
