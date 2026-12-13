// #321: [MapTo] wrote `new Target(source.X)` into a file the analyzers left out, so the target constructor's
// Spec.Requires was never checked and Boom was proved. The projection is proved now, and its call breaks the precondition.
// @expect: rejected
// @witness: Corpus.Generated.MapToCaller.Boom()
using Verifiable.Contracts;

namespace Corpus.Generated;

[Verifiable]
public sealed record Target
{
    public int Q { get; }

    public Target(int x)
    {
        Spec.Requires(x > 0, "x must be positive");
        Q = 100 / x;
    }
}

[Verifiable]
[MapTo(typeof(Target))]
public sealed record Source(int X);

[Verifiable]
public static class MapToCaller
{
    public static int Boom()
    {
        Spec.Ensures<int>(r => r >= 0, "non-negative");
        return new Source(0).ToTarget().Q;
    }
}
