// `this with { Value = 0 }` is not a valid R3RcvWPos, yet calling its instance method assumes `this` keeps IsValid.
// Value's init is private (#145), so only the type itself can write this `with`.
// @expect: rejected
// @witness: Corpus.Types.R3RcvAliasWith.Caller(Corpus.Types.R3RcvWPos.From(3))
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3RcvWPos
{
    public static bool IsValid(int value) => value > 0;

    public int ReadPos()
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        var v = Value;
        return v;
    }

    public int ReadZeroed()
    {
        Spec.Ensures<int>(r => r > 0, "Still positive.");
        return (this with { Value = 0 }).ReadPos();
    }
}

[Verifiable]
public static class R3RcvAliasWith
{
    public static int Caller(R3RcvWPos p)
    {
        Spec.Ensures<int>(r => r > 0, "Still positive.");
        return p.ReadZeroed();
    }
}
