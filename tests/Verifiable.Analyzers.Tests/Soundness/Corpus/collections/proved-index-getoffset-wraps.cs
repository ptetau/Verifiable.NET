// A correct program: GetOffset of an index from the end wraps to 32 bits (as the BCL does), and the contracts say so; a non-negative length does not wrap.
// @expect: proved
using System;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexGetOffsetWrapsProved
{
    public static int Wrapped(int length)
    {
        Spec.Requires(length == int.MinValue, "The smallest length.");
        Spec.Ensures<int>(r => r == int.MaxValue, "^1 of int.MinValue wraps to int.MaxValue.");
        return Index.FromEnd(1).GetOffset(length);
    }

    public static int Normal(int length)
    {
        Spec.Requires(length >= 3 && length <= 100, "A length.");
        Spec.Ensures<int>(r => r == length - 3, "^3 of length items is at length - 3.");
        return Index.FromEnd(3).GetOffset(length);
    }

    public static int Everywhere(int length)
    {
        Spec.Ensures<int>(r => r == unchecked(length - 2), "The offset of ^2 is length - 2 modulo 2^32.");
        return Index.FromEnd(2).GetOffset(length);
    }
}
