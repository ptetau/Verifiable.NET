// #318 control: an alias the generator completes, with nothing of its own but IsValid, is still compared as its Value,
// by ==, by Equals and inside a tuple.
// @expect: proved
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("A count is not negative.")]
public readonly partial record struct Tally
{
    public static bool IsValid(int value) => value >= 0;
}

[Verifiable]
public static class TallyEquality
{
    public static bool Eq(Tally a, Tally b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return a == b;
    }

    public static bool Same(Tally a, Tally b)
    {
        Spec.Requires(a.Value == b.Value, "The same value.");
        Spec.Ensures<bool>(r => r, "Equal values are equal.");
        return a.Equals(b);
    }

    public static bool TupleEq(Tally a, Tally b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return (a, 1) == (b, 1);
    }
}
