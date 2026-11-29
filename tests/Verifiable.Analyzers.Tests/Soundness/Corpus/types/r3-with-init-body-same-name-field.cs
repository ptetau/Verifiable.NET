// `with { B = v }` runs B's init accessor, which clamps the value before storing it; it is not a plain store of v.
// @expect: rejected
// @witness: Corpus.Types.WithInitClamp.Set(-5)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly record struct Clamped(int A)
{
    private readonly int b;
    public int B { get => b; init { b = value < 0 ? 0 : value; } }
}

[Verifiable]
public static class WithInitClamp
{
    public static int Set(int v)
    {
        Spec.Requires(v >= -100 && v <= 100, "A small number.");
        Spec.Ensures<int>(r => r == v, "B is what was written.");
        var c = new Clamped(1);
        return (c with { B = v }).B;
    }
}
