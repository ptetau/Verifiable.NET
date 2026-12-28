// IEquatable<T>.Equals on a value of a type parameter throws NullReferenceException when the receiver is a null string
// or record: the receiver must be shown not null (#228).
// @expect: rejected
// @open-types: set aside
// @witness: Corpus.Types.GenericEquatableNullReceiver.OfStrings(null, "a")
using System;
using Verifiable.Contracts;

namespace Corpus.Types;

[Verifiable]
public static class GenericEquatableNullReceiver
{
    internal static bool Eq<T>(T a, T b) where T : IEquatable<T> => a.Equals(b);

    public static bool OfStrings(string? a, string? b) => Eq(a!, b!);
}
