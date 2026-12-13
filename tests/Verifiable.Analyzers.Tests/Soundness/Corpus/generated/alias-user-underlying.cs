// #332: the generated CompareTo and ToString of an alias run the underlying type's own, which here is the project's and
// not proved; they were trusted as template code. Both throw DivideByZeroException for a zero X.
// @expect: rejected
// @witness: Corpus.Generated.WrappedCompare.Cmp(Corpus.Generated.WrappedFactory.Zero(), Corpus.Generated.WrappedFactory.Zero())
// @witness: Corpus.Generated.WrappedCompare.Str(Corpus.Generated.WrappedFactory.Zero())
using System;
using Verifiable.Contracts;

namespace Corpus.Generated;

public readonly record struct WrappedInner(int X) : IComparable<WrappedInner>
{
    public int CompareTo(WrappedInner other) => 100 / X;

    public override string ToString() => (100 / X).ToString();
}

[TypeAlias<WrappedInner>("Any value.")]
public readonly partial record struct Wrapped
{
    public static bool IsValid(WrappedInner value) => true;
}

public static class WrappedFactory
{
    public static Wrapped Zero() => new(new WrappedInner(0));
}

[Verifiable]
public static class WrappedCompare
{
    public static int Cmp(Wrapped a, Wrapped b)
    {
        Spec.Ensures<int>(r => r == r, "Any.");
        return a.CompareTo(b);
    }

    public static string Str(Wrapped a)
    {
        Spec.Ensures<string>(r => r == r, "Any.");
        return a.ToString();
    }
}
