// A correct program under [CheckedArithmetic], where int and long are bit-vectors: a value and its complement together have all
// the bits set, and the population count of a power of two is 1.
// @expect: proved
using System.Numerics;
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
[CheckedArithmetic]
public static class PopCountChecked
{
    public static int Complement(int x)
    {
        Spec.Ensures<int>(r => r == 32, "Each bit is set in the value or in its complement.");
        return int.PopCount(x) + int.PopCount(~x);
    }

    public static long ComplementLong(long x)
    {
        Spec.Ensures<long>(r => r == 64L, "Each bit is set in the value or in its complement.");
        return long.PopCount(x) + long.PopCount(~x);
    }

    public static int PowerOfTwo(int x)
    {
        Spec.Requires(int.IsPow2(x), "A power of two.");
        Spec.Ensures<int>(r => r == 1, "One bit.");
        return BitOperations.PopCount((uint)x);
    }
}
