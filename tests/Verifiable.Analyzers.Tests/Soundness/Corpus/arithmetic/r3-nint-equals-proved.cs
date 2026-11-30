// The instance Equals of nint and nuint is value equality, at both widths of the process.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
public static class R3NintEqualsProved
{
    public static bool Same(nint a, nint b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Value equality.");
        return a.Equals(b);
    }

    public static bool SameU(nuint a, nuint b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Value equality.");
        return a.Equals(b);
    }

    public static bool Reflexive(nint a)
    {
        Spec.Ensures<bool>(r => r, "A value equals itself.");
        return a.Equals(a);
    }

    public static bool DifferentByOne(nuint a)
    {
        Spec.Requires(a < nuint.MaxValue, "Room for the next value.");
        Spec.Ensures<bool>(r => !r, "Different values.");
        return a.Equals(a + 1);
    }
}
