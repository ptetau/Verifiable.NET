// Under [CheckedArithmetic] an int compared with a list's Count: below 3, n fits a three-item list.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedCountVsInt
{
    public static bool Fits(int n)
    {
        Spec.Requires(n < 3, "Fewer than three.");
        Spec.Ensures<bool>(r => r, "n is below the count.");
        var xs = ImmutableList.Create(10, 20, 30);
        return n < xs.Count;
    }

    public static int Room(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "At most three.");
        Spec.Ensures<int>(r => r >= 0 && r <= 3, "What is left.");
        var xs = ImmutableList.Create(10, 20, 30);
        return xs.Count - n;
    }
}
