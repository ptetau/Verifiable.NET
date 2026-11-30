// Two ints added as nint never overflow in a 64-bit process, but do in a 32-bit one, where an AnyCPU assembly also runs.
// @expect: rejected
// @no-witness: wrong only in a 32-bit process (int.MaxValue + 1 wraps); the corpus runs 64-bit, where the sum is exact
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintSumOfInts
{
    public static nint Add(int a, int b)
    {
        Spec.Ensures<nint>(r => (long)r == (long)a + b, "The exact sum.");
        nint x = a;
        return x + b;
    }
}
