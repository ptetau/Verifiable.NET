// Deconstructing a null record throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Types.DeconstructNull.First(null)
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record Duo5(int A, int B);

[Verifiable]
public static class DeconstructNull
{
    public static int First(Duo5? p)
    {
        Spec.Ensures<int>(r => true, "Returns.");
        var (a, _) = p!;
        return a;
    }
}
