// new R3RcvPos(x) with x <= 0 is not a valid R3RcvPos, yet calling its instance method assumes `this` keeps IsValid.
// @expect: rejected
// @witness: Corpus.Types.R3RcvAliasCtor.Caller(-1)
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3RcvPos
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
public static class R3RcvAliasCtor
{
    public static int Caller(int x)
    {
        Spec.Ensures<int>(r => r > 0, "Still positive.");
        return new R3RcvPos(x).ReadPos();
    }
}
