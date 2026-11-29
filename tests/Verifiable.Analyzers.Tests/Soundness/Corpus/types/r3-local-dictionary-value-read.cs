// A dictionary built here holds an account that breaks its [Invariant]; reading the value back must not assume it.
// @expect: rejected
// @witness: Corpus.Types.R3LocalDict.Read(-1)
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3LDAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3LocalDict
{
    public static int Read(int x)
    {
        Spec.Ensures<int>(r => r >= 0, "Non-negative.");
        var d = ImmutableDictionary<int, R3LDAccount>.Empty.SetItem(1, new R3LDAccount(x));
        return d[1].Balance;
    }
}
