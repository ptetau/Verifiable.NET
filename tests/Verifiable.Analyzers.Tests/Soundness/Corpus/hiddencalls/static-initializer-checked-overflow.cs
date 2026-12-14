// #350: a static initializer adds past int.MaxValue in a checked context.
// The holder is not [Verifiable], and its static initialization counted as computing values only, so nothing checked it.
// Reading SoHolder.K runs it first. F() throws TypeInitializationException.
// @expect: rejected
// @witness: Corpus.HiddenCalls.SoDemo.F()
using Verifiable.Contracts;

namespace Corpus.HiddenCalls;

public static class SoHolder
{
    public static readonly int One = 1;
    public static readonly int K = checked(int.MaxValue + One);
}

[Verifiable]
public static class SoDemo
{
    public static int F()
    {
        Spec.Ensures<int>(r => r == 1, "Wrong: reading SoHolder.K first runs a static initializer that throws.");
        return SoHolder.K == 1 ? 1 : 1;
    }
}
