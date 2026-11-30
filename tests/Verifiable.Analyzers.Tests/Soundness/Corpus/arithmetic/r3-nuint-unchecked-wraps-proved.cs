// Unchecked nuint arithmetic wraps at the width of the process: 0 - 1 is nuint.MaxValue at both widths.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public static class R3NuintUnchecked
{
    public static nuint Prev(nuint a)
    {
        Spec.Requires(a == 0, "Pinned.");
        Spec.Ensures<nuint>(r => r == nuint.MaxValue && r >= uint.MaxValue, "Wraps to the top.");
        return a - 1;
    }

    public static nint AllOnes(nint a)
    {
        Spec.Requires(a == -1, "Pinned.");
        Spec.Ensures<nint>(r => r == -1, "Still all ones.");
        return (nint)(nuint)a;
    }
}
