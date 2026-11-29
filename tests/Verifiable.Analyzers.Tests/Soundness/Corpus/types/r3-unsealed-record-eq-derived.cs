// Equality on an unsealed record also compares the runtime type, so a base and a derived instance with the same base fields differ.
// @expect: rejected
// @witness: Corpus.Types.UnsealedEq.Same(new Corpus.Types.UB(1), new Corpus.Types.UD(1, 2))
using Verifiable.Contracts;

namespace Corpus.Types;

public record UB(int X);

public record UD(int X, int Y) : UB(X);

[Verifiable]
public static class UnsealedEq
{
    public static bool Same(UB a, UB b)
    {
        Spec.Requires(a is not null && b is not null, "Both present.");
        Spec.Requires(a!.X == b!.X, "Same X.");
        Spec.Ensures<bool>(r => r, "They are equal.");
        return a == b;
    }
}
