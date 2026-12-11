// #268: a lambda's result goes to the delegate's return type. `x => x!` gave null as a NlsSquare, so Select built an
// ImmutableList<NlsSquare> holding a null, which First was proved to read: Selected() throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Collections.NlsApp.Selected()
using System.Collections.Immutable;
using System.Linq;
using Verifiable.Contracts;

namespace Corpus.Collections;

[Verifiable]
public sealed record NlsSquare(int Size)
{
    public int Seven() => 7;
}

[Verifiable]
public static class NlsApp
{
    public static int First(ImmutableList<NlsSquare> xs)
    {
        Spec.Requires(xs.Count > 0, "Not empty.");
        Spec.Ensures<int>(r => r == 7, "Every square has seven.");
        return xs[0].Seven();
    }

    public static int Selected()
    {
        Spec.Ensures<int>(r => r == 7, "Wrong: the element is null.");
        ImmutableList<NlsSquare?> m = [null];
        ImmutableList<NlsSquare> xs = m.Select(x => x!).ToImmutableList();
        return xs.Count > 0 ? First(xs) : 7;
    }
}
