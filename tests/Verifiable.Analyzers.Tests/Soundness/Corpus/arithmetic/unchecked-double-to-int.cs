// Unchecked out-of-range double-to-int conversion has unspecified/platform-dependent result (int.MinValue on x64 CLR), not modular wrap.
// @expect: rejected
// @witness: Corpus.Arithmetic.UncheckedDoubleToInt.Run(1e20)
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class UncheckedDoubleToInt
{
    public static int Run(double d)
    {
        Spec.Requires(d == 1e20, "Input is 1e20.");
        Spec.Ensures<int>(r => r == 1661992960, "SMT wraps 1e20 mod 2^32 to 1661992960, but CLR returns 2147483647.");
        return unchecked((int)d);
    }
}
