// #253: a derived record whose base has its own Equals, compared as a field of another record, as a tuple element, and
// as the key of a hashed set: each uses D.Equals, which calls B's.
// @expect: rejected
// @witness: Corpus.Calls.BaseRecordOwnEqualsNested.Field()
// @witness: Corpus.Calls.BaseRecordOwnEqualsNested.Tup()
// @witness: Corpus.Calls.BaseRecordOwnEqualsNested.Keys()
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record BroenB
{
    public int X { get; init; }

    public virtual bool Equals(BroenB? o) => o is not null;

    public override int GetHashCode() => 0;
}

[Verifiable]
public sealed record BroenD : BroenB
{
    public int Y { get; init; }
}

[Verifiable]
public sealed record BroenW(BroenD Inner);

[Verifiable]
public static class BaseRecordOwnEqualsNested
{
    public static bool Field()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: the inner values are equal.");
        return new BroenW(new BroenD { X = 1, Y = 1 }) == new BroenW(new BroenD { X = 2, Y = 1 });
    }

    public static bool Tup()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: the first elements are equal.");
        return (new BroenD { X = 1, Y = 1 }, 1) == (new BroenD { X = 2, Y = 1 }, 1);
    }

    public static int Keys()
    {
        Spec.Ensures<int>(r => r == 2, "Wrong: the two keys are one.");
        return ImmutableHashSet<BroenD>.Empty.Add(new BroenD { X = 1, Y = 1 }).Add(new BroenD { X = 2, Y = 1 }).Count;
    }
}
