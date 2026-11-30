// Under [CheckedArithmetic] the sum of two lengths overflows when the arrays hold 2^31 items between them.
// The witness wraps two arrays of 2^30 bytes that are never written, so the run touches little memory.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3CheckedSizeSum.Both(System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(System.GC.AllocateUninitializedArray<byte>(1 << 30)), System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(System.GC.AllocateUninitializedArray<byte>(1 << 30)))
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[CheckedArithmetic]
public static class R3CheckedSizeSum
{
    public static int Both(ImmutableArray<byte> a, ImmutableArray<byte> b)
    {
        Spec.Requires(!a.IsDefault && !b.IsDefault, "Two arrays.");
        return checked(a.Length + b.Length);
    }
}
