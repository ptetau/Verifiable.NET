// #350: a static initializer calls "ab".Substring(5), whose start is past the end of the string.
// The holder is not [Verifiable], and its static initialization counted as computing values only, so nothing checked it.
// Reading SsHolder.K runs it first. F() throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.SsDemo.F()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SsHolder
{
    public static readonly string S = "ab".Substring(5);
    public static readonly int K = 1;
}

[Verifiable]
public static class SsDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: reading SsHolder.K first runs a static initializer that throws.");
        return SsHolder.K == 1 ? 1 : 1;
    }
}
