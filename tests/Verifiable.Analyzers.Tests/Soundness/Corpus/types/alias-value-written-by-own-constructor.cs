// #366: the type's own constructor writes `Value` after the positional constructor has checked it, so an invalid
// AwcPos is built and proved code assumes it keeps IsValid. The write is VER008 in every build.
// @expect: rejected
// @witness: Corpus.Types.AliasValueWrittenByOwnConstructor.Caller(new Corpus.Types.AwcPos(true))
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct AwcPos
{
    public static bool IsValid(int value) => value > 0;

    public AwcPos(bool broken)
        : this(1)
    {
        if (broken)
        {
            Value = -1;
        }
    }
}

[Verifiable]
public static class AliasValueWrittenByOwnConstructor
{
    public static int Caller(AwcPos p)
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        return p.Value;
    }
}
