// #350: a static initializer reads the Length of a static field that is null.
// The holder is not [Verifiable], and its static initialization counted as computing values only, so nothing checked it.
// Reading SnHolder.K runs it first. F() throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.SnDemo.F()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SnHolder
{
    public static readonly string? N = null;
    public static readonly int K = N!.Length;
}

[Verifiable]
public static class SnDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: reading SnHolder.K first runs a static initializer that throws.");
        return SnHolder.K == 1 ? 1 : 1;
    }
}
