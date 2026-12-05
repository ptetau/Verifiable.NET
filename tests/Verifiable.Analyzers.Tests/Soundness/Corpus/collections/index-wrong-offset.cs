// ^2 is Length - 2, not Length - 1.
// @expect: rejected
// @witness: Corpus.Collections.IndexWrongOffset.Offset(5)
using System;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public static class IndexWrongOffset
{
    public static int Offset(int n)
    {
        Spec.Requires(n >= 2 && n <= 100, "A length.");
        Spec.Ensures<int>(r => r == n - 1, "Wrong: ^2 is n - 2.");
        Index i = ^2;
        return i.GetOffset(n);
    }
}
