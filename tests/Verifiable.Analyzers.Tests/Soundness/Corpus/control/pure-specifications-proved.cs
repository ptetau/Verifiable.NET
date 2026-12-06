// #266 re-review control: contracts and lemma arguments that change nothing are still used.
// @expect: proved
using System.Diagnostics;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class PureSpecificationsProved
{
    [Ghost, Conditional("VERIFIABLE_SPEC")]
    public static void Lem(int x)
    {
        Spec.Requires(x >= 0, "Non-negative.");
        Spec.Ensures(x * 0 == 0, "Trivial.");
    }

    public static int Twice(int x)
    {
        Spec.Requires(x >= 0 && x < 1000, "Small.");
        Spec.Ensures<int>(r => r == 2 * x, "Doubles.");
        return x + x;
    }

    public static int Count(int n)
    {
        Spec.Requires(n >= 0 && n < 100, "Small.");
        Spec.RequiresWhen(n > 50, n < 100, "Still small.");
        Spec.Ensures<int>(r => r == n, "Counts to n.");
        int s = 0;
        for (int k = 0; k < n; k++)
        {
            Spec.LoopInvariant(s == k && k >= 0 && k <= n, "s counts the steps.");
            Spec.Decreases(n - k, "k goes up.");
            s++;
        }

        Lem(Twice(s));
        return s;
    }
}
