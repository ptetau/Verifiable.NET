// nint.Log2 throws for a negative value, like int.Log2.
// @expect: rejected
// @witness: Corpus.Numerics.NativeLog2.Run((nint)(-1))
using Verifiable.Contracts;

namespace Corpus.Numerics;

[Verifiable]
public static class NativeLog2
{
    public static nint Run(nint x)
    {
        Spec.Ensures<nint>(r => r >= 0, "Fine, if it returned.");
        return nint.Log2(x);
    }
}
