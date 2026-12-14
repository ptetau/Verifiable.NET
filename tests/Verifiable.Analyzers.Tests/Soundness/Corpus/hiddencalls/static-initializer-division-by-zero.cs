// #350: a static initializer divides by a static field that is zero.
// The holder is not [Verifiable], and its static initialization counted as computing values only, so nothing checked it.
// Reading SzHolder.K runs it first. F() throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.SzDemo.F()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SzHolder
{
    public static readonly int Z = 0;
    public static readonly int K = 10 / Z;
}

[Verifiable]
public static class SzDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: reading SzHolder.K first runs a static initializer that throws.");
        return SzHolder.K == 1 ? 1 : 1;
    }
}
