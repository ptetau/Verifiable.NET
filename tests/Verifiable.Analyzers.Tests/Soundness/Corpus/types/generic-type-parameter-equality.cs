// Equality on a value of a type parameter is the Equals of the type argument, which may be anything: for a class whose
// Equals is false even for itself, an interval is not equal to itself. Refused, never assumed reflexive.
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericTypeParameterEquality.OddPair()
using Verifiable.Contracts;

namespace Corpus.Types;

public sealed class Odd
{
    public override bool Equals(object? obj) => false;

    public override int GetHashCode() => 0;
}

public readonly record struct Pair2<T>(T A, T B);

[Verifiable]
public static class GenericTypeParameterEquality
{
    public static bool Same<T>(Pair2<T> p)
    {
        Spec.Ensures<bool>(r => r, "Wrong: Odd is never equal to itself.");
        return p == p;
    }

    public static bool OddPair() => Same(new Pair2<Odd>(new Odd(), new Odd()));
}
