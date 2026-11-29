// Math.DivRem writes the remainder (1) to rem through its out parameter, so rem is no longer 5.
// @expect: rejected
// @witness: Corpus.Control.DivRemOut.Run(0)
using System;
using Verifiable.Contracts;

namespace Corpus.Control;

[Verifiable]
public static class DivRemOut
{
    public static int Run(int n)
    {
        Spec.Requires(n >= 0 && n <= 3, "Small inputs.");
        Spec.Ensures<int>(r => r == 5, "rem keeps its value.");
        var rem = 5;
        _ = Math.DivRem(10, 3, out rem);
        return rem;
    }
}
