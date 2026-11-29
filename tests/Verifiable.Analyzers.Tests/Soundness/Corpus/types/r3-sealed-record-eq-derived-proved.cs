// A correct program: a sealed record has no derived records, so two with equal fields are equal.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed record SB(int X);

public record SBBase(int X);

public sealed record SBD(int X, int Y) : SBBase(X);

[Verifiable]
public static class SealedEq
{
    public static bool Same(SB a, SB b)
    {
        Spec.Requires(a is not null && b is not null, "Both present.");
        Spec.Requires(a!.X == b!.X, "Same X.");
        Spec.Ensures<bool>(r => r, "They are equal.");
        return a == b;
    }

    public static bool SameDerived(SBD a, SBD b)
    {
        Spec.Requires(a is not null && b is not null, "Both present.");
        Spec.Requires(a!.X == b!.X && a.Y == b.Y, "Same X and Y.");
        Spec.Ensures<bool>(r => r, "They are equal.");
        return a == b;
    }
}
