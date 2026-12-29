// A generic [Ghost] lemma is proved for every type argument where it is declared: a wrong one is refuted, so a caller
// cannot rely on it at any instantiation (#228).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.GenericLemmaWrong.Twice(System.Collections.Immutable.ImmutableArray.Create("a", "b", "c"))
using System.Collections.Immutable;
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GenericLemmaWrong
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    internal static void Count<T>(ImmutableArray<T> xs, int n)
    {
        Spec.Requires(!xs.IsDefault && n >= 0 && n <= xs.Length, "A prefix of xs.");
        Spec.Decreases(n, "n goes down.");
        Spec.Ensures(Spec.Sum(0, n, i => 1L) == 2L * n, "Wrong: one per item, not two.");
        if (n > 0) Count(xs, n - 1);
    }

    public static long Twice(ImmutableArray<string> xs)
    {
        Spec.Requires(!xs.IsDefault, "An array.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => 1L), "One per item.");
        Count(xs, xs.Length);
        return 2L * xs.Length;
    }
}
