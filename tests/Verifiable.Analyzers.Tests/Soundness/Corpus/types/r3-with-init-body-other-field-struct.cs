// `with { B = v }` runs B's hand-written init accessor, which stores 2 * v in another field; the write is not dropped.
// @expect: rejected
// @witness: Corpus.Types.WithInitBodyStruct.Set(1)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly record struct Doubled(int A)
{
    private readonly int _b;
    public int B { get => _b; init => _b = value * 2; }
}

[Verifiable]
public static class WithInitBodyStruct
{
    public static int Set(int v)
    {
        Spec.Requires(v >= 1 && v <= 100, "A small number.");
        Spec.Ensures<int>(r => r == 0, "The write of B is lost.");
        var d = new Doubled(1);
        return (d with { B = v }).B;
    }
}
