// A sequence built here holds an account that breaks its [Invariant]; reading the element back must not assume it.
// @expect: rejected
// @known-bug: an element read from any sequence is assumed to keep its type's rules, even when the sequence was built here from an unchecked value (left open in #145; a generic method that returns ImmutableList.Create(default(T)!) reaches it the same way)
// @witness: Corpus.Types.R3LocalSeq.Read(-1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3LAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3LocalSeq
{
    public static int Read(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        var xs = ImmutableList<R3LAccount>.Empty.Add(new R3LAccount(x));
        var a = xs[0];
        return a.Balance;
    }
}
