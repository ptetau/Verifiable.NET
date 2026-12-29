// A generic helper is expanded for its type arguments, not trusted beyond its body: Flip swaps the ends.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.GenericHelperSwapped.Low(1, 2)
using Verifiable.Contracts;

namespace Corpus.Calls;

public readonly record struct Ends<T>(T Lo, T Hi);

[Verifiable]
public static class GenericHelperSwapped
{
    public static Ends<T> Flip<T>(Ends<T> e) => new Ends<T>(e.Hi, e.Lo);

    public static int Low(int lo, int hi)
    {
        Spec.Ensures<int>(r => r == lo, "Wrong: Flip swaps the ends.");
        return Flip(new Ends<int>(lo, hi)).Lo;
    }
}
