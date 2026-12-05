// ^k with a negative k throws ArgumentOutOfRangeException when it is built as an Index value.
// @expect: rejected
// @witness: Corpus.Collections.IndexNegativeFromEnd.Make(-1)
using System;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexNegativeFromEnd
{
    public static int Make(int k)
    {
        Spec.Ensures<int>(r => r == k, "Claims the value is k for any k.");
        Index i = ^k;
        return i.Value;
    }
}
