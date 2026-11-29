// Pair's [Invariant] A + B >= 0 is written under [UncheckedArithmetic], so A + B wraps there: Pair(int.MinValue, -1)
// keeps it (the sum wraps to int.MaxValue). Read as exact arithmetic in default-mode code it would give B > 0 when A < 0.
// @expect: rejected
// @witness: Corpus.Arithmetic.R3UncheckedInvariantUse.Run()
using Verifiable.Contracts;

namespace Corpus.Arithmetic;

[Verifiable]
[UncheckedArithmetic]
public sealed record R3WrapPair(int A, int B)
{
    [Invariant("The wrapped sum is not negative.")]
    public bool SumOk() => A + B >= 0;
}

[Verifiable]
public static class R3UncheckedInvariantUse
{
    public static int Second(R3WrapPair p)
    {
        Spec.Requires(p.A < 0, "A is negative.");
        Spec.Ensures<int>(r => r > 0, "Positive.");
        return p.B;
    }

    [Unverifiable]
    public static int Run() => Second(new R3WrapPair(int.MinValue, -1));
}
