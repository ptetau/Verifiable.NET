// A correct program: IsEvenInteger and IsOddInteger are complements, and agree with the remainder, negative values included.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class EvenOddFacts
{
    public static bool Even(int x)
    {
        Spec.Ensures<bool>(r => r == (x % 2 == 0), "The remainder is 0 for an even value, whatever its sign.");
        return int.IsEvenInteger(x);
    }

    public static bool Odd(long x)
    {
        Spec.Ensures<bool>(r => r == (x % 2 != 0) && r != long.IsEvenInteger(x), "Odd is not even.");
        return long.IsOddInteger(x);
    }

    public static bool UnsignedOdd(uint x)
    {
        Spec.Ensures<bool>(r => r == ((x & 1u) == 1u), "Bit 0.");
        return uint.IsOddInteger(x);
    }
}
