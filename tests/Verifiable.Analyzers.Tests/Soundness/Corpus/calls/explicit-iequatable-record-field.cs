// #266 review: an explicit IEquatable<K>.Equals is not a method named Equals, but EqualityComparer<K>.Default runs it,
// and the compiler's Equals of W compares Inner with that comparer. The model compared Inner's fields.
// @expect: rejected
// @witness: Corpus.Calls.ExplicitIEquatableField.Eq()
using System;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public sealed record EiefK(int V) : IEquatable<EiefK>
{
    bool IEquatable<EiefK>.Equals(EiefK? o) => o is not null;

    public override int GetHashCode() => 0;
}

[Verifiable]
public sealed record EiefW(EiefK Inner);

[Verifiable]
public static class ExplicitIEquatableField
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: K's explicit Equals says the inner values are equal.");
        return new EiefW(new EiefK(1)) == new EiefW(new EiefK(2));
    }
}
