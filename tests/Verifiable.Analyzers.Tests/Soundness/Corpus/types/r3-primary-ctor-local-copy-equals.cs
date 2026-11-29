// Get reads x through a local copy, so the struct keeps x in a hidden field and two boxes with different x are not Equal.
// @expect: rejected
// @witness: Corpus.Types.R3PrimaryCopy.Same(1, 2)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly struct R3PcBox(int x)
{
    public int Get()
    {
        int copy = x;
        return copy;
    }
}

[Verifiable]
public static class R3PrimaryCopy
{
    public static bool Same(int a, int b)
    {
        Spec.Ensures<bool>(r => r, "Any two boxes are equal.");
        return new R3PcBox(a).Equals(new R3PcBox(b));
    }
}
