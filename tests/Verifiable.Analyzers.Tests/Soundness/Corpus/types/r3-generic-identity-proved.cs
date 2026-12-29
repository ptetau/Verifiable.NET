// A generic method's result is not assumed to keep T's rules, so a caller that needs them tests the value first.
// @expect: proved
// @open-types: set aside
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Positive.")]
public readonly partial record struct R3GIPos
{
    public static bool IsValid(int value) => value > 0;
}

[Verifiable]
public static class R3GenIdentity
{
    public static T Same<T>(T x) => x;

    public static int Use(int n)
    {
        Spec.Requires(n > 0, "Positive.");
        Spec.Ensures<int>(r => r > 0, "Positive.");
        var v = Same(R3GIPos.From(n)).Value;
        return v > 0 ? v : 1;
    }
}
