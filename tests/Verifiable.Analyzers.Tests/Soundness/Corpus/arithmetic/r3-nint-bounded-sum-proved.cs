// A nint sum whose operands are bounded so that it fits 32 bits is right at both widths.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintBoundedSum
{
    public static nint Add(nint a, nint b)
    {
        Spec.Requires(a >= -1000000000 && a <= 1000000000, "Fits 31 bits.");
        Spec.Requires(b >= -1000000000 && b <= 1000000000, "Fits 31 bits.");
        Spec.Ensures<nint>(r => r == a + b && r >= -2000000000 && r <= 2000000000, "The exact sum.");
        return a + b;
    }
}
