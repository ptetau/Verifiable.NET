// `b ?? Twice((int)a)`: the explicit cast nested in a call inside `??` still throws when `a` is null.
// @expect: rejected
// @witness: Corpus.Controls.CoalesceNestedCast.Run(null, null)
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class CoalesceNestedCast
{
    public static int Twice(int x)
    {
        Spec.Requires(x >= -1000 && x <= 1000, "Small.");
        Spec.Ensures<int>(r => r == x * 2, "Doubles.");
        return x * 2;
    }

    public static int Run(int? a, int? b)
    {
        Spec.Requires(a == null || (a >= -1000 && a <= 1000), "Small.");
        Spec.Ensures<int>(r => r >= 0 || r < 0, "Returns an int without throwing.");
        return b ?? Twice((int)a);
    }
}
