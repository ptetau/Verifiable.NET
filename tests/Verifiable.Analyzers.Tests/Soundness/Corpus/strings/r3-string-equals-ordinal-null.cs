// s.Equals(t, Ordinal) on a null receiver throws NullReferenceException.
// @expect: rejected
// @witness: Corpus.Strings.EqNull.Eq(null, "a")
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class EqNull
{
    public static bool Eq(string? s, string t)
    {
        return s!.Equals(t, StringComparison.Ordinal);
    }
}
