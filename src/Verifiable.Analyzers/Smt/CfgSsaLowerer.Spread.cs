using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Verifiable.Analyzers.Smt;

/// <summary>
/// A spread in a collection expression, <c>[.. xs, x]</c> (decision 0017): the items of an <c>ImmutableArray&lt;T&gt;</c> or
/// <c>ImmutableList&lt;T&gt;</c> of the same item type, in order, as <c>AddRange</c> adds them.
/// </summary>
internal sealed partial class CfgSsaLowerer
{
    /// <summary>
    /// The items after <paramref name="spread"/> is put behind the first <paramref name="count"/> ones, how many it adds, and
    /// the items themselves when they are known.
    /// </summary>
    private (string Elements, string Added, IReadOnlyList<SmtTypedTerm>? Items) LowerSpread(
        ISpreadOperation spread, ICollectionExpressionOperation collection, ITypeSymbol elemType, string elements, string count,
        string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var what = $"Spread element in collection expression '{collection.Syntax}'";
        var source = SkipSequenceConversions(spread.Operand);
        var other = LowerSequenceArgument(source, gamma, env, emitObligations, inlineDepth, what);
        if (!_types.TryGetSequenceInfo(other.Type, out _, out var otherId, out var otherElem, out _) ||
            !spread.ElementConversion.IsIdentity || !SymbolEqualityComparer.Default.Equals(otherElem, elemType))
        {
            throw new ContractLoweringException($"{what} is not modelled: the items must be an ImmutableArray or ImmutableList of the same item type.");
        }

        CheckSpreadKeepsParts(source, other, collection, gamma, emitObligations);
        var added = $"(seq_count_{otherId} {other.Term})";
        var otherElements = $"(seq_elems_{otherId} {other.Term})";
        var items = _knownConcreteSequences.TryGetValue(other.Term, out var known) ? known : null;
        if (count == "0")
        {
            // First: the items are those of the source, at the same indexes, which keeps facts about it easy to use.
            return (otherElements, added, items);
        }

        var k = $"__ver_cat_{++_quantifierCounter}";
        return ($"(lambda (({k} Int)) (ite (< {k} {count}) (select {elements} {k}) (select {otherElements} (- {k} {count}))))", added, items);
    }

    /// <summary>
    /// The new collection's type can say that its items (or their parts) are not null where the source's type does not
    /// (<c>ImmutableList&lt;string&gt; ys = [.. xs]</c> of an <c>ImmutableList&lt;string?&gt;</c>, which C# only warns about).
    /// Its readers rely on that, so it must be proved, as where the source itself is handed to such a type (#268).
    /// </summary>
    private void CheckSpreadKeepsParts(IOperation source, SmtTypedTerm value, ICollectionExpressionOperation collection, string gamma, bool emitObligations)
    {
        if (!ChecksThrowingOperations(emitObligations) || (SourceType(source) ?? source.Type) is not INamedTypeSymbol from ||
            collection.Type is not INamedTypeSymbol { TypeArguments.Length: 1 } to)
        {
            return;
        }

        var target = from.OriginalDefinition.Construct(to.TypeArguments, to.TypeArgumentNullableAnnotations);
        CheckNestedNonNull(value, _translator.PartsAsKnown(value.Type, from), target, gamma, source.Syntax.GetLocation(), new NonNullTarget(
            target,
            $"the items spread into '{Shown(to)}'",
            $"The items spread into '{Shown(to)}' must be non-null",
            $"The new collection is a '{Shown(to)}', whose items are not nullable, and the code that reads it relies on that."), depth: 0);
    }

    /// <summary>The sum of two counts, as a literal when both are.</summary>
    private static string AddCounts(string a, string b) =>
        int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var x) && int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            ? (x + y).ToString(CultureInfo.InvariantCulture)
            : a == "0" ? b : $"(+ {a} {b})";
}
