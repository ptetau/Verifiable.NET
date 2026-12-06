// #253 controls: a derived record whose bases use the compiler's Equals is still compared field by field and keys a
// hashed set; a GetHashCode written by hand plays no part in a list's Contains, which never hashes (#266).
// @expect: proved
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Calls;

[Verifiable]
public record BrepB
{
    public int X { get; init; }
}

[Verifiable]
public sealed record BrepD : BrepB
{
    public int Y { get; init; }
}

[Verifiable]
public sealed record BrepHK(int X)
{
    public override int GetHashCode() => X;
}

[Verifiable]
public static class BaseRecordEqualityProved
{
    public static bool Ne(int a, int b)
    {
        Spec.Ensures<bool>(r => r == (a == b), "Equal exactly when the base fields are.");
        return new BrepD { X = a, Y = 1 } == new BrepD { X = b, Y = 1 };
    }

    public static bool Has(int a)
    {
        Spec.Ensures<bool>(r => r, "An equal key is found.");
        return ImmutableHashSet<BrepD>.Empty.Add(new BrepD { X = a, Y = 1 }).Contains(new BrepD { X = a, Y = 1 });
    }

    public static bool InList(int a)
    {
        Spec.Ensures<bool>(r => r, "An equal item is found.");
        return ImmutableList<BrepHK>.Empty.Add(new BrepHK(a)).Contains(new BrepHK(a));
    }
}
