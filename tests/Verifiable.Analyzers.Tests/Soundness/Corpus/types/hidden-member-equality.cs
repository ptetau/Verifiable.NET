// #249: the compiler's Equals compares both backing fields, HeB.Size and the HeD.Size that hides it. The model had one
// field per name, so the two stores of the constructor went to one place and the two records looked equal.
// @expect: rejected
// @witness: Corpus.Types.HiddenEquality.Eq()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public record HeB
{
    public int Size { get; init; }
}

[Verifiable]
public sealed record HeD : HeB
{
    public new int Size { get; init; }

    public HeD(int b, int d)
    {
        base.Size = b;
        Size = d;
    }
}

[Verifiable]
public static class HiddenEquality
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => r, "Wrong: the base sizes differ, so Equals is false.");
        return new HeD(1, 5) == new HeD(2, 5);
    }
}
