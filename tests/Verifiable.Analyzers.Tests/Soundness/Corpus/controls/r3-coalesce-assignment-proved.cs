// A correct program: `??` and `??=` on nullable ints give the value when there is one and the fallback otherwise.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Controls;

[Verifiable]
public static class CoalesceAssignment
{
    public static long Run(int? a, int? b, int c)
    {
        Spec.Requires(c >= -1000 && c <= 1000, "Small.");
        Spec.Requires(a == null || (a >= -1000 && a <= 1000), "Small.");
        Spec.Requires(b == null || (b >= -1000 && b <= 1000), "Small.");
        Spec.Ensures<long>(r => r == (a.HasValue ? a.Value : b.HasValue ? b.Value : c) + (b.HasValue ? b.Value : c), "Value or fallback.");
        long first = a ?? b ?? c;
        int? d = b;
        d ??= c;
        return first + (int)d;
    }
}
