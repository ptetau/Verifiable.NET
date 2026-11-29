// `with { B = v }` runs B's init accessor, which clamps through the `field` keyword; B is stored, but not as written.
// @expect: rejected
// @witness: Corpus.Types.WithFieldKeyword.Set(-5)
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct NonNeg(int A)
{
    public int B { get; init => field = value < 0 ? 0 : value; }
}

[Verifiable]
public static class WithFieldKeyword
{
    public static int Set(int v)
    {
        Spec.Requires(v >= -100 && v <= 100, "A small number.");
        Spec.Ensures<int>(r => r == v, "B is what was written.");
        var c = new NonNeg(1);
        return (c with { B = v }).B;
    }
}
