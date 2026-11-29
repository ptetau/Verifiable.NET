// An [Unverifiable] implicit conversion returns a type alias without checking its rule (default is 0, but the rule is
// > 0). A [Verifiable] caller must not use it as if it were verified code. (Before #146 every user-defined conversion was
// trusted as pure, so the caller "proved" that the converted value keeps the rule.)
// @expect: rejected
// @witness: Corpus.Calls.R3UnverifiableConversion.Get(5)
using Verifiable.Contracts;

namespace Corpus.Calls;

[TypeAlias<int>("Must be positive.")]
public readonly partial record struct Positive3
{
    public static bool IsValid(int value) => value > 0;
}

public readonly record struct Raw3(int V)
{
    [Unverifiable]
    public static implicit operator Positive3(Raw3 r) => default;
}

[Verifiable]
public static class R3UnverifiableConversion
{
    public static int Get(int v)
    {
        Spec.Ensures<int>(r => r > 0, "A converted value keeps the rule.");
        Positive3 p = new Raw3(v);
        return p.Value;
    }
}
