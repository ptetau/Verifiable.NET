// The three lines add up to the tax, not to zero: the sum of a list built from known items is computed, not assumed.
// @expect: rejected
// @witness: Corpus.Collections.BuiltListSumWrong.Entry(100, 15)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class BuiltListSumWrong
{
    public static ImmutableList<long> Entry(long net, long vat)
    {
        Spec.Requires(net > 0 && net < 1_000_000 && vat >= 0 && vat < 1_000_000, "Sensible amounts.");
        Spec.Ensures<ImmutableList<long>>(r => Spec.Sum(0, r.Count, k => (decimal)r[k]) == 0m, "It balances.");
        return [net + vat, -net, 0];
    }
}
