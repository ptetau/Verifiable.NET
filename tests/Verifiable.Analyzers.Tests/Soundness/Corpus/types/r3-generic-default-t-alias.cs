// MakeDefault<T>() returns default(T); at T = R3GDPos that is a value whose Value is 0, which breaks IsValid.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.R3GenDefault.Use()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3GDPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3GenDefault
{
    public static T MakeDefault<T>() => default!;

    public static int Use()
    {
        Spec.Ensures<int>(r => r > 0, "A valid value is positive.");
        return MakeDefault<R3GDPos>().Value;
    }
}
