// #343: the template's CompareTo and ToString were trusted for any .NET underlying type. Comparer<T>.Default throws
// for ImmutableList<int> (neither list is comparable), and over Exception the generated CompareTo and ToString run a
// derived type's own code, here one that divides by zero.
// @expect: rejected
// @witness: Corpus.Generated.NotBuiltForUse.CmpBag(Corpus.Generated.NotBuiltForFactory.Bag(1), Corpus.Generated.NotBuiltForFactory.Bag(2))
// @witness: Corpus.Generated.NotBuiltForUse.CmpErr(Corpus.Generated.NotBuiltForFactory.Err(), Corpus.Generated.NotBuiltForFactory.Err())
// @witness: Corpus.Generated.NotBuiltForUse.StrErr(Corpus.Generated.NotBuiltForFactory.Err())
using System;
using System.Collections.Immutable;
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<ImmutableList<int>>("Any list.")]
public readonly partial record struct ListAlias
{
    public static bool IsValid(ImmutableList<int> value) => true;
}

public sealed class EvilException : Exception, IComparable
{
    public static int Zero;

    public int CompareTo(object? other) => 100 / Zero;

    public override string ToString() => (100 / Zero).ToString();
}

[TypeAlias<Exception>("Any exception.")]
public readonly partial record struct ErrorAlias
{
    public static bool IsValid(Exception value) => true;
}

public static class NotBuiltForFactory
{
    public static ListAlias Bag(int item) => new(ImmutableList<int>.Empty.Add(item));

    public static ErrorAlias Err() => new(new EvilException());
}

[Verifiable]
public static class NotBuiltForUse
{
    public static int CmpBag(ListAlias a, ListAlias b)
    {
        Spec.Ensures<int>(r => r == r, "Any.");
        return a.CompareTo(b);
    }

    public static int CmpErr(ErrorAlias a, ErrorAlias b)
    {
        Spec.Ensures<int>(r => r == r, "Any.");
        return a.CompareTo(b);
    }

    public static string StrErr(ErrorAlias a)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return a.ToString();
    }
}
