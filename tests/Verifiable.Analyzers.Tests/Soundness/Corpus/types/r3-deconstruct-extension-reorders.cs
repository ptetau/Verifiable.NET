// An extension Deconstruct (chosen by its arity over the record's own) gives the parts in its own order, not the fields'.
// @expect: rejected
// @witness: Corpus.Types.DeconstructExtension.First(new Corpus.Types.P5(1, 2))
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public readonly record struct P5(int A, int B);

public static class P5Parts
{
    public static void Deconstruct(this P5 p, out int b, out int a, out int zero)
    {
        b = p.B;
        a = p.A;
        zero = 0;
    }
}

[Verifiable]
public static class DeconstructExtension
{
    public static int First(P5 p)
    {
        Spec.Ensures<int>(r => r == p.A, "Claims the first part is A.");
        var (first, _, _) = p;
        return first;
    }
}
