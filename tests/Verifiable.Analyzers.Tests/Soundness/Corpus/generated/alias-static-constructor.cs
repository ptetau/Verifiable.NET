// #318: the static initialization of a [TypeAlias] struct was not checked, as if the attribute vouched for it; here its
// static constructor throws the first time the record struct's == runs.
// @expect: rejected
// @witness: Corpus.Generated.LoudEquality.Same(default(Corpus.Generated.Loud), default(Corpus.Generated.Loud))
using System;
using Verifiable.Contracts;

namespace Corpus.Generated;

[TypeAlias<int>("Any number.")]
public readonly partial record struct Loud
{
    static Loud()
    {
        throw new InvalidOperationException("static initialization");
    }

    public static bool IsValid(int value) => true;
}

[Verifiable]
public static class LoudEquality
{
    public static bool Same(Loud a, Loud b)
    {
        Spec.Ensures<bool>(r => r == (a.Value == b.Value), "Structural.");
        return a == b;
    }
}
