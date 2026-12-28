using System.Collections.Generic;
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
    /// <summary>A collection expression with a spread in it: each written item, and the items of each spread, one after the other.</summary>
    private SmtTypedTerm LowerCollectionWithSpread(ICollectionExpressionOperation collection, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var type = collection.Type!;
        if (!_types.TryGetSequenceInfo(type, out var seqSort, out var seqId, out var elemType, out var isImmArr))
        {
            throw new ContractLoweringException($"Collection expression '{collection.Syntax}' of type '{type.Name}' is not modelled; only an empty one is.");
        }

        var elements = ItemsOf(seqId, _types.GetEmptySequenceTerm(type));
        var count = "0";
        // The items themselves, as long as every one is known.
        List<SmtTypedTerm>? known = [];
        foreach (var element in collection.Elements)
        {
            if (element is ISpreadOperation spread)
            {
                var added = LowerSpread(spread, collection, elemType!, gamma, env, emitObligations, inlineDepth);
                elements = Concatenated(elements, count, added.Elements);
                count = AddCounts(count, added.Count);
                known = added.Known is null || known is null ? null : [.. known, .. added.Known];
                continue;
            }

            var item = _translator.ConvertTo(LowerExpression(element, gamma, env, emitObligations, inlineDepth), elemType!);
            elements = SmtPrinter.Print(SmtTerm.Terms.Call("store", ListItems, SmtTerm.Raw(elements, ListItems), SmtTerm.Raw(count, SmtSort.Int), SmtTerm.Raw(item.Term, ListItem)));
            count = AddCounts(count, "1");
            known?.Add(item);
        }

        RequireImmutableArrayFits(isImmArr, count, collection.Syntax.ToString(), collection.Syntax.GetLocation(), gamma, emitObligations);
        // A collection expression builds a new list (#131).
        var identity = isImmArr ? null : NewCollectionIdentity();
        var bound = BindSsaValue("seq", new SmtTypedTerm(_types.BuildSequenceTerm(seqSort, elements, count, isImmArr, isDefault: false, identity: identity), type));
        if (known is not null)
        {
            _knownConcreteSequences[bound.Term] = known;
        }

        return bound;
    }

    /// <summary>The items of what is spread, how many there are, and the items themselves when they are known.</summary>
    private (string Elements, string Count, IReadOnlyList<SmtTypedTerm>? Known) LowerSpread(
        ISpreadOperation spread, ICollectionExpressionOperation collection, ITypeSymbol elemType, string gamma, BlockEnv env, bool emitObligations, int inlineDepth)
    {
        var what = $"Spread element in collection expression '{collection.Syntax}'";
        var source = SkipSequenceConversions(spread.Operand);
        var value = LowerSequenceArgument(source, gamma, env, emitObligations, inlineDepth, what);
        if (!_types.TryGetSequenceInfo(value.Type, out _, out var id, out var sourceElem, out _) ||
            !spread.ElementConversion.IsIdentity || !SymbolEqualityComparer.Default.Equals(sourceElem, elemType))
        {
            throw new ContractLoweringException($"{what} is not modelled: the items must be an ImmutableArray or ImmutableList of the same item type.");
        }

        CheckSpreadKeepsParts(source, value, collection, gamma, emitObligations);
        _knownConcreteSequences.TryGetValue(value.Term, out var known);
        return (ItemsOf(id, value.Term), SmtPrinter.Print(SmtTerm.Terms.Call($"seq_count_{Digits(id)}", SmtSort.Int, SmtTerm.Raw(value.Term, ListItem))), known);
    }

    /// <summary>The first <paramref name="count"/> items of one array, then the items of another.</summary>
    private string Concatenated(string first, string count, string second)
    {
        if (count is "0")
        {
            // The items of the source at the same indexes, which keeps facts about it easy to use.
            return second;
        }

        var index = $"__ver_cat_{Digits(++_quantifierCounter)}";
        var k = SmtTerm.Terms.Var(index, SmtSort.Int);
        var length = SmtTerm.Raw(count, SmtSort.Int);
        return SmtPrinter.Print(SmtTerm.Terms.ArrayOf(index, SmtTerm.Terms.Ite(
            SmtTerm.Terms.Lt(k, length),
            SmtTerm.Terms.Call("select", ListItem, SmtTerm.Raw(first, ListItems), k),
            SmtTerm.Terms.Call("select", ListItem, SmtTerm.Raw(second, ListItems), SmtTerm.Terms.Sub(k, length)))));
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
    private static string AddCounts(string a, string b)
    {
        if (a is "0") return b;

        return int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var x) && int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            ? Digits(x + y)
            : SmtPrinter.Print(SmtTerm.Terms.Add(SmtTerm.Raw(a, SmtSort.Int), SmtTerm.Raw(b, SmtSort.Int)));
    }

    /// <summary>The sort of an item, whatever it really is: the terms here only move items, and the lowerer checked their types.</summary>
    private static readonly SmtSort ListItem = SmtSort.Datatype("Item");

    private static readonly SmtSort ListItems = SmtSort.Array(SmtSort.Int, ListItem);

    private static string ItemsOf(int sequenceId, string sequence) =>
        SmtPrinter.Print(SmtTerm.Terms.Call($"seq_elems_{Digits(sequenceId)}", ListItems, SmtTerm.Raw(sequence, ListItem)));

    private static string Digits(int number) => number.ToString(CultureInfo.InvariantCulture);
}
