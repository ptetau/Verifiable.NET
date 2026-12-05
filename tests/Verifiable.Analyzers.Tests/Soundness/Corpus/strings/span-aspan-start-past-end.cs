// AsSpan(start) throws ArgumentOutOfRangeException when start is past the end of the string.
// @expect: rejected
// @witness: Corpus.Strings.SpanStartPastEnd.Tail("ab", 3)
// @witness: Corpus.Strings.SpanStartPastEnd.Tail("", -1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SpanStartPastEnd
{
    public static int Tail(string s, int k)
    {
        Spec.Requires(s != null, "A string.");
        Spec.Ensures<int>(r => r >= 0, "A length is never negative.");
        return s.AsSpan(k).Length;
    }
}
