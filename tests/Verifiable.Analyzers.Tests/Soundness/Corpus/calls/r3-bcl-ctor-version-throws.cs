// new Version(major, minor) throws ArgumentOutOfRangeException for a negative part.
// @expect: rejected
// @witness: Corpus.Calls.BclCtorVersion.Make(-1)
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class BclCtorVersion
{
    public static int Make(int major)
    {
        Spec.Requires(major >= -5 && major <= 5, "A small number.");
        Spec.Ensures<int>(r => r == 1, "Returns one.");
        var v = new Version(major, 0);
        return 1;
    }
}
