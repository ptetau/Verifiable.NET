// A [Verifiable] struct implements a contracted interface method and breaks its promise; callers through the interface trust the promise.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Calls.IfaceImpl.Call(new Corpus.Calls.BadNext())
using Verifiable.Contracts;

namespace Corpus.Calls;

public interface INext
{
    [Verifiable]
    int Next()
    {
        Spec.Ensures<int>(r => r >= 1, "Positive.");
        return 1;
    }
}

[Verifiable]
public readonly record struct BadNext : INext
{
    public int Next() => 0;
}

[Verifiable]
public static class IfaceImpl
{
    public static int Call(BadNext n)
    {
        Spec.Ensures<int>(r => r >= 1, "Relies on the interface's promise.");
        return ((INext)n).Next();
    }
}
