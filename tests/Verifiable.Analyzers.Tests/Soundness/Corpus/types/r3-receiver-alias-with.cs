// `default(R3RcvWPos)` is not a valid R3RcvWPos, yet calling its instance method assumes `this` keeps IsValid.
// The type's own part wrote `this with { Value = 0 }` here until Value became get-only (#366): the compiler refuses it.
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
        return default(R3RcvWPos).ReadPos();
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
