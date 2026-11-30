// The count of a nint shift is masked to 6 bits in a 64-bit process and to 5 bits in a 32-bit one: 1 << 40 is 256 there.
// @expect: rejected
// @no-witness: wrong only in a 32-bit process, where (nint)1 << 40 is 256; the corpus runs 64-bit
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintShift
{
    public static nint Shl(nint x, int n)
    {
        Spec.Requires(x == 1 && n == 40, "Pinned.");
        Spec.Ensures<nint>(r => (long)r == 1L << 40, "2 to the 40th.");
        return x << n;
    }
}
