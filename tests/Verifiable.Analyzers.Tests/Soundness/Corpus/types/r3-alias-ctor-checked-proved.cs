// A [TypeAlias] built with `new` from a value that meets IsValid is valid, and its instance methods may rely on it.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3CtorOkPos
{
    public static bool IsValid(int value) => value > 0;

    public int ReadPos()
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        var v = Value;
        return v;
    }
}

[Verifiable]
public static class R3AliasCtorOk
{
    public static int Make(int x)
    {
        Spec.Requires(x > 0, "Positive.");
        Spec.Ensures<int>(r => r > 0, "Still positive.");
        return new R3CtorOkPos(x).ReadPos();
    }
}
