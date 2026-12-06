// #266 review: a [TypeAlias<T>] struct was compared as its underlying value even when it declares its own Equals, which
// the record struct's == runs.
// @expect: rejected
// @witness: Corpus.Types.ConstrainedStructOwnEquals.Eq()
using Verifiable.Contracts;

namespace Corpus.Types;

[TypeAlias<int>("Small numbers.")]
public readonly partial record struct CsoeN
{
    public static bool IsValid(int value) => value >= 0 && value <= 100;

    public bool Equals(CsoeN other) => true;

    public override int GetHashCode() => 0;
}

[Verifiable]
public static class ConstrainedStructOwnEquals
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: N's own Equals says 1 and 2 are equal.");
        return CsoeN.From(1) == CsoeN.From(2);
    }
}
