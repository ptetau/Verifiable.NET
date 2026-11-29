// A derived positional record deconstructs in its own parameter order (X, A, B), not in the order its fields are stored (A, B, X).
// @expect: rejected
// @witness: Corpus.Types.DeconstructDerivedOrder.First(new Corpus.Types.Derived5(1, 2, 3))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record Base5(int A, int B);

[Verifiable]
public sealed record Derived5(int X, int A, int B) : Base5(A, B);

[Verifiable]
public static class DeconstructDerivedOrder
{
    public static int First(Derived5 d)
    {
        Spec.Requires(d != null, "A record.");
        Spec.Ensures<int>(r => r == d.A, "Claims the first part is A.");
        var (x, _, _) = d;
        return x;
    }
}
