// A correct program: Take and Skip clamp their count, Reverse turns the order round, Append and Prepend add at the ends, Concat joins,
// Zip pairs up to the shorter, Distinct keeps the first of equal items.
// @expect: proved
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class LinqStepsProved
{
    public static int Taken(int n)
    {
        Spec.Ensures<int>(r => r == (n <= 0 ? 0 : n >= 3 ? 3 : n), "Take clamps to 0..Count.");
        return ImmutableArray.Create(1, 2, 3).Take(n).Count();
    }

    public static int Skipped(int n)
    {
        Spec.Ensures<int>(r => r == (n <= 0 ? 3 : n >= 3 ? 0 : 3 - n), "Skip clamps to 0..Count.");
        return ImmutableList.Create(1, 2, 3).Skip(n).Count();
    }

    public static int Turned(int a, int b)
    {
        Spec.Ensures<int>(r => r == b, "The last item first.");
        return ImmutableArray.Create(a, b).Reverse().First();
    }

    public static int Ends(int a, int b)
    {
        Spec.Ensures<int>(r => r == b, "Append adds at the end, Prepend at the start.");
        return ImmutableList.Create(a).Append(b).Prepend(a).Last();
    }

    public static int Joined(int a, int b)
    {
        Spec.Ensures<int>(r => r == b, "The second sequence follows.");
        return ImmutableList.Create(a).Concat(ImmutableArray.Create(b)).ElementAt(1);
    }

    public static int Paired(int a, int b)
    {
        Spec.Ensures<int>(r => r == 1, "One pair.");
        return ImmutableList.Create(a, b).Zip(ImmutableList.Create(b)).Count();
    }

    public static int Distinct(int a, int b)
    {
        Spec.Ensures<int>(r => r == (a == b ? 1 : 2), "Equal items count once.");
        return ImmutableList.Create(a, b, a).Distinct().Count();
    }
}
