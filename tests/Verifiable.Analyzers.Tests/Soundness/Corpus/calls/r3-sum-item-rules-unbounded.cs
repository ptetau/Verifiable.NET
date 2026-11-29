// Like r3-sum-item-rules-alias-proved, but an amount has no upper bound: two amounts of decimal.MaxValue overflow the
// sum, which throws.
// @expect: rejected
// @witness: Corpus.Calls.R3SumItemRulesUnbounded.Total(System.Collections.Immutable.ImmutableArray.Create(new Corpus.Calls.R3SumBigAmount(decimal.MaxValue), new Corpus.Calls.R3SumBigAmount(decimal.MaxValue)))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[TypeAlias<decimal>("An amount is never negative.")]
public readonly partial record struct R3SumBigAmount
{
    public static bool IsValid(decimal value) => value >= 0m;
}

[Verifiable]
public static class R3SumItemRulesUnbounded
{
    public static decimal Total(ImmutableArray<R3SumBigAmount> amounts)
    {
        Spec.Requires(!amounts.IsDefault, "A real list.");
        return Spec.Sum(0, amounts.Length, i => amounts[i].Value);
    }
}
