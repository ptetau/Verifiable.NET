// A static field may still be unset at one call and set at the next.
// @expect: rejected
// @no-witness: refused because the prover cannot see what the method reads
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public static class NamedMethodReadsStatic
{
    private static readonly int Limit = 7;

    public static int Read(int x)
    {
        var limit = Limit;
        return x > limit ? 1 : 0;
    }

    public static int Use(int x)
    {
        Spec.Ensures<int>(r => r == Read(x), "What Read gives.");
        return Read(x);
    }
}
