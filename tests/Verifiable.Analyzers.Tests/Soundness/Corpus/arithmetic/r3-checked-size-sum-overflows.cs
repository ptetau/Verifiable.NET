// Under [CheckedArithmetic] the sum of two lengths overflows when the arrays hold 2^31 items between them.
// No witness: showing it at run time needs two arrays of 2^30 items, which crashed the macOS CI runner (7 GB) by holding
// that memory while other tests ran. The analyzer must still reject the sum; CollectionSizeWidthTests checks the
// overflow obligation it emits.
// @expect: rejected
// @no-witness: the overflow needs two arrays of 2^30 items at run time, more memory than a CI runner can hold beside the suite.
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
