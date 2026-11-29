// A static readonly field with no initializer holds default(R3SFPos), whose Value is 0; reading it must not assume IsValid.
// @expect: rejected
// @witness: Corpus.Types.R3StaticField.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3SFPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3StaticField
{
    public static readonly R3SFPos Uninit;

    public static int Read()
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        return Uninit.Value;
    }
}
