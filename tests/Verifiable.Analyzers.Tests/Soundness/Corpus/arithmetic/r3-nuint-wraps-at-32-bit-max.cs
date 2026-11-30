// uint.MaxValue + 1 as nuint is 2^32 in a 64-bit process and wraps to 0 in a 32-bit one.
// @expect: rejected
// @no-witness: wrong only in a 32-bit process, where the sum wraps to 0; the corpus runs 64-bit
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3NuintWrap
{
    public static nuint Next(uint a)
    {
        Spec.Ensures<nuint>(r => r > a, "Grows.");
        nuint x = a;
        return x + 1;
    }
}
