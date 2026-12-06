// #253: the compiler's D.Equals(D?) calls base.Equals((B?)other), which is B's own Equals: it ignores X. The model
// compared every field, X included, so the two values looked different.
// @expect: rejected
// @witness: Corpus.Calls.BaseRecordOwnEquals.Eq()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record BroeB
{
    public int X { get; init; }

    public virtual bool Equals(BroeB? o) => o is not null;

    public override int GetHashCode() => 0;
}

[Verifiable]
public sealed record BroeD : BroeB
{
    public int Y { get; init; }
}

[Verifiable]
public static class BaseRecordOwnEquals
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: B's Equals ignores X, so the values are equal.");
        return new BroeD { X = 1, Y = 1 } == new BroeD { X = 2, Y = 1 };
    }
}
