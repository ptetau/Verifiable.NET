// Under [CheckedArithmetic] an int parameter in 0..Length-1 indexes the array safely.
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedIndexFromInt
{
    public static int At(int i)
    {
        Spec.Requires(i >= 0 && i < 3, "In range.");
        Spec.Ensures<int>(r => r == 10 * (i + 1), "The item at i.");
        var xs = ImmutableArray.Create(10, 20, 30);
        return xs[i];
    }

    public static int Last(int x)
    {
        Spec.Ensures<int>(r => r == x, "The last item.");
        var xs = ImmutableList.Create(1, 2, x);
        return xs[xs.Count - 1];
    }
}
