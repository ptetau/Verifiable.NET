// #253: the Equals that ignores X is two records up the chain; the compiler's Equals of each record calls its base's.
// @expect: rejected
// @witness: Corpus.Calls.BaseRecordOwnEqualsTwoLevels.Eq()
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record Broe2B
{
    public int X { get; init; }

    public virtual bool Equals(Broe2B? o) => o is not null;

    public override int GetHashCode() => 0;
}

[Verifiable]
public record Broe2M : Broe2B
{
    public int Z { get; init; }
}

[Verifiable]
public sealed record Broe2D : Broe2M
{
    public int Y { get; init; }
}

[Verifiable]
public static class BaseRecordOwnEqualsTwoLevels
{
    public static bool Eq()
    {
        Spec.Ensures<bool>(r => !r, "Wrong: B's Equals ignores X, so the values are equal.");
        return new Broe2D { X = 1, Y = 1 } == new Broe2D { X = 2, Y = 1 };
    }
}
