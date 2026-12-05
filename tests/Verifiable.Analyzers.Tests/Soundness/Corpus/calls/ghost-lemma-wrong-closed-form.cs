// A [Ghost] lemma with a wrong closed form (n(n+1)/2 is the sum up to n, not below it): its proof must fail, so a
// caller cannot rely on it.
// @expect: rejected
// @witness: Corpus.Calls.GhostLemmaWrongClosedForm.Closed(3)
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class GhostLemmaWrongClosedForm
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void Triangle(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "Small n.");
        Spec.Decreases(n, "n goes down.");
        Spec.Ensures(Spec.Sum(0, n, k => (long)k) == (long)n * (n + 1) / 2, "Wrong: this is 0 + 1 + ... + n.");
        if (n > 0) Triangle(n - 1);
    }

    public static long Closed(int n)
    {
        Spec.Requires(n >= 0 && n <= 1000, "Small n.");
        Spec.Ensures<long>(r => r == Spec.Sum(0, n, k => (long)k), "The sum of the numbers below n.");
        Triangle(n);
        return (long)n * (n + 1) / 2;
    }
}
