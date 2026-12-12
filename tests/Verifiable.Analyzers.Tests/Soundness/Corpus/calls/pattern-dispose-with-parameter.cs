// A ref struct's pattern `Dispose(int k = 0)` is called by `using` with a default argument; it is not verified, and it divides by zero.
// @expect: rejected
// @witness: Corpus.Calls.ParameterisedDispose.Run()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public readonly ref struct Scoped
{
    [Unverifiable]
    public void Dispose(int k = 0)
    {
        var z = k;
        _ = 1 / z;
    }
}

[Verifiable]
public static class ParameterisedDispose
{
    public static int Run()
    {
        Spec.Ensures<int>(r => r == 0, "Returns zero.");
        using var r = new Scoped();
        return 0;
    }
}
