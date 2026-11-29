// A list built in a loop holds an account that breaks its [Invariant]; the loop head must not assume its items keep it.
// @expect: rejected
// @witness: Corpus.Types.R3LoopSeq.Read(-1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3LLAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3LoopSeq
{
    public static int Read(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        var xs = ImmutableList<R3LLAccount>.Empty;
        for (var i = 0; i < 1; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= 1 && xs.Count == i, "One item per pass.");
            Spec.Decreases(1 - i, "Counts up to one.");
            xs = xs.Add(new R3LLAccount(x));
        }
        return xs.Count > 0 ? xs[0].Balance : 0;
    }
}
