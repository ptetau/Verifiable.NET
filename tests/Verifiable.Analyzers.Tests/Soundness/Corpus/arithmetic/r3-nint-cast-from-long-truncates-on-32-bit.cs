// An unchecked (nint)long keeps the value in a 64-bit process and truncates it to 32 bits in a 32-bit one.
// @expect: rejected
// @no-witness: wrong only in a 32-bit process, where (nint)3000000000L is -1294967296; the corpus runs 64-bit
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintFromLong
{
    public static nint Narrow(long a)
    {
        Spec.Requires(a >= 0 && a <= uint.MaxValue, "Fits 32 unsigned bits.");
        Spec.Ensures<nint>(r => (long)r == a, "Kept.");
        return unchecked((nint)a);
    }
}
