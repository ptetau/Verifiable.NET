// 1.0m and 1.00m are equal, but this method tells them apart, so no function of the value stands for it.
// @expect: rejected
// @no-witness: refused because the prover cannot see what the method reads
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class NamedMethodReadsScale
{
    public static int Printed(decimal d)
    {
        var text = "" + d;
        return text.Length;
    }

    public static bool Same(decimal a, decimal b)
    {
        Spec.Requires(a == b, "Equal.");
        Spec.Ensures<bool>(r => Printed(a) == Printed(b), "Wrong for 1.0m and 1.00m.");
        return true;
    }
}
