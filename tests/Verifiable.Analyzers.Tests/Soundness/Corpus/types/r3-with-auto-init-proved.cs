// A correct program: `with` on stored auto-properties (positional and `init`-only) sets exactly those members.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Pair(int A)
{
    public int B { get; init; }
}

[Verifiable]
public static class WithAutoInit
{
    public static int Set(int v)
    {
        Spec.Requires(v >= -100 && v <= 100, "A small number.");
        Spec.Ensures<int>(r => r == v + 3, "A and B are what was written.");
        var p = new Pair(1) { B = 2 };
        var q = p with { A = 3, B = v };
        return q.A + q.B;
    }
}
