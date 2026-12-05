// A [Ghost] lemma proved by induction (its recursive call is the induction step), called from code for its postcondition.
// @expect: proved
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GhostLemmaTriangle
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void Triangle(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "Small n.");
        Spec.Decreases(n, "n goes down.");
        Spec.Ensures(Spec.Sum(0, n, k => (long)k) == (long)n * (n - 1) / 2, "0 + 1 + ... + (n - 1).");
        if (n > 0) Triangle(n - 1);
    }

    public static long Closed(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "Small n.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k), "The sum of the numbers below n.");
        Triangle(n);
        return (long)n * (n - 1) / 2;
    }
}
