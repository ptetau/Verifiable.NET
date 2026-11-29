// `with { B = v }` on a sealed record class runs B's hand-written init accessor, which stores v + 1 in another field.
// @expect: rejected
// @witness: Corpus.Types.WithInitBodyClass.Set(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Shifted(int A)
{
    private readonly int _b;
    public int B { get => _b; init => _b = value + 1; }
}

[Verifiable]
public static class WithInitBodyClass
{
    public static int Set(int v)
    {
        Spec.Requires(v >= 1 && v <= 100, "A small number.");
        Spec.Ensures<int>(r => r == v, "B is what was written.");
        var s = new Shifted(1);
        return (s with { B = v }).B;
    }
}
