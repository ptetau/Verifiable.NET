// A hand-written Deconstruct is code the caller's proof cannot see: this one divides by the denominator, which may be zero.
// @expect: rejected
// @witness: Corpus.Types.DeconstructThrows.Parts(0)
using Verifiable.Contracts;

namespace Corpus.Types;

public readonly record struct Ratio(int N, int D)
{
    public void Deconstruct(out int whole, out int rest)
    {
        whole = N / D;
        rest = N % D;
    }
}

[Verifiable]
public static class DeconstructThrows
{
    public static int Parts(int d)
    {
        Spec.Requires(d >= 0 && d <= 10, "A small denominator.");
        Spec.Ensures<int>(r => true, "Returns.");
        var (w, _) = new Ratio(7, d);
        return w;
    }
}
