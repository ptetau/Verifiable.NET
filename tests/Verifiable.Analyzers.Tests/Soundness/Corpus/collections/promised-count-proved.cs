// Promised (decision 0018): a count equals the number of lines that match.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record CountedLine(int Account, long Units);

[Verifiable]
public static class PromisedCount
{
    public static int Positive(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Count, k => xs[k] > 0 ? 1 : 0), "One for each positive item.");
        return xs.Count(x => x > 0);
    }

    public static int OfAccount(ImmutableArray<CountedLine> lines, int account)
    {
        Spec.Requires(!lines.IsDefault, "An initialized array.");
        Spec.Requires(Spec.ForAll(0, lines.Length, k => lines[k] != null), "No missing lines.");
        Spec.Ensures<int>(r => r == Spec.Sum(0, lines.Length, k => lines[k].Account == account ? 1 : 0), "One for each line of the account.");
        return lines.Count(l => l.Account == account);
    }

    public static int Filtered(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Count, k => xs[k] > 0 ? 1 : 0), "One for each positive item.");
        return xs.Where(x => x > 0).Count();
    }

    public static int TwoConditions(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Count, k => xs[k] > 0 && xs[k] < 10 ? 1 : 0), "One for each small positive item.");
        return xs.Count(x => x > 0 && x < 10);
    }

    public static int Loop(ImmutableList<int> xs)
    {
        Spec.Ensures<int>(r => r == Spec.Sum(0, xs.Count, k => xs[k] > 0 ? 1 : 0), "One for each positive item.");
        var n = 0;
        for (var i = 0; i < xs.Count; i++)
        {
            Spec.LoopInvariant(i >= 0 && i <= xs.Count && n >= 0 && n <= i && n == Spec.Sum(0, i, k => xs[k] > 0 ? 1 : 0), "Counted so far.");
            Spec.Decreases(xs.Count - i, "i goes up.");
            if (xs[i] > 0) n++;
        }
        return n;
    }
}
