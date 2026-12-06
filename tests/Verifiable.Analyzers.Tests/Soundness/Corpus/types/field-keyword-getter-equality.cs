// #252 review: a property whose getter is hand-written over the field keyword has a backing field the model held no slot
// for. With the getter left out of verification nothing was reported, and two records that differ in X were proved equal.
// @expect: rejected
// @witness: Corpus.Types.FieldKeywordEquality.Eq()
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public sealed record FkeR
{
    public int X { [Unverifiable] get => field; init; }
}

[Verifiable]
public static class FieldKeywordEquality
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => r, "Wrong: Equals compares X's backing field.");
        return new FkeR { X = 1 } == new FkeR { X = 2 };
    }
}
