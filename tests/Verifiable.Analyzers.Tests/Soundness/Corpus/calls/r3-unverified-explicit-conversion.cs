// An explicit conversion in a type that is not [Verifiable] is unverified code: it adds one. A
// [Verifiable] caller must not rely on it. (Before #146 every user-defined conversion was trusted as pure.)
// @expect: rejected
// @witness: Corpus.Calls.R3UnverifiedExplicitConversion.Same(5)
using Verifiable.Contracts;

namespace Corpus.Calls;

public readonly record struct Cents3(int V)
{
    public static explicit operator int(Cents3 c) => c.V + 1;
}

[Verifiable]
public static class R3UnverifiedExplicitConversion
{
    public static int Same(int v)
    {
        Spec.Requires(v >= 0 && v <= 1000, "A small amount.");
        Spec.Ensures<int>(r => r == v, "Converting keeps the amount.");
        return (int)new Cents3(v);
    }
}
