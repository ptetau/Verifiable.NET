// #251 re-review (already on main): D is nested in B, so B's private X is accessible where D is declared, and the
// compiler binds D's positional X to it: D's Deconstruct reads B.X (9). The model passed over every private inherited
// member and read the stored A.X (5), so `a == d.AX()` was proved. Accessibility is now the compiler's rule, and B.X is
// computed, so the pattern is refused.
// @expect: rejected
// @witness: Corpus.Types.HdnUse.Pat(new Corpus.Types.HdnB.HdnD(5))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HdnA
{
    public int X { get; init; }
    public int AX() => X;
}

[Verifiable]
public record HdnB : HdnA
{
    private new int X => 9;

    [Verifiable]
    public sealed record HdnD(int X) : HdnB;
}

[Verifiable]
public static class HdnUse
{
    public static bool Pat(HdnB.HdnD d)
    {
        Spec.Requires(d != null, "d");
        Spec.Ensures<bool>(r => r, "the pattern's X is A's X");
        return d is HdnB.HdnD(var a) && a == d.AX();
    }
}
