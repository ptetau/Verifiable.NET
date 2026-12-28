// A correct program: a generic [Ghost] lemma, proved by induction once for every type argument and assumed at a call for
// strings (#228).
// @expect: proved
// @open-types: set aside
using System.Collections.Immutable;
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GenericLemmaProved
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    internal static void Count<T>(ImmutableArray<T> xs, int n)
    {
        Spec.Requires(!xs.IsDefault && n >= 0 && n <= xs.Length, "A prefix of xs.");
        Spec.Decreases(n, "n goes down.");
        Spec.Ensures(Spec.Sum(0, n, i => 1L) == n, "One per item.");
        if (n > 0) Count(xs, n - 1);
    }

    public static long Size(ImmutableArray<string> xs)
    {
        Spec.Requires(!xs.IsDefault, "An array.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, xs.Length, i => 1L), "One per item.");
        Count(xs, xs.Length);
        return xs.Length;
    }
}
