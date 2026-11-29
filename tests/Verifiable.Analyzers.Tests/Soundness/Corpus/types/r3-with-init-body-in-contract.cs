// A `with` in a postcondition runs B's hand-written init accessor, which stores 2 * v in another field; it is not dropped.
// @expect: rejected
// @witness: Corpus.Types.WithInitBodyContract.Keep(1)
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Twice(int A)
{
    private readonly int _b;
    public int B { get => _b; init => _b = value * 2; }
}

[Verifiable]
public static class WithInitBodyContract
{
    public static int Keep(int v)
    {
        Spec.Requires(v >= 1 && v <= 100, "A small number.");
        Spec.Ensures<int>(r => r == (new Twice(1) with { B = v }).B, "Claims the with leaves B at zero.");
        return 0;
    }
}
