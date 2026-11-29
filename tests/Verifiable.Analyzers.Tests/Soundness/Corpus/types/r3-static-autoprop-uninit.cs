// A static get-only auto-property with no initializer holds default(R3SPos), whose Value is 0, yet reading it assumed IsValid.
// @expect: rejected
// @witness: Corpus.Types.R3StaticUninit.Read()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3SPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3StaticUninit
{
    public static R3SPos Uninit { get; }

    public static int Read()
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        return Uninit.Value;
    }
}
