// A static auto-property initialized with an account that breaks the [Invariant]; reading it assumed the invariant.
// @expect: rejected
// @witness: Corpus.Types.R3StaticBad.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record R3SAccount(int Balance)
{
    [Invariant("A balance is never negative.")]
    public bool NonNegative() => Balance >= 0;
}

[Verifiable]
public static class R3StaticBad
{
    public static R3SAccount Bad { get; } = new R3SAccount(-100);

    public static int Read()
    {
        Spec.Ensures<int>(r => r >= 0, "A valid account has a non-negative balance.");
        return Bad.Balance;
    }
}
