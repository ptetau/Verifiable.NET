// The span of a null string is empty, but AsSpan(1) of it throws: the start is checked against a length of 0.
// @expect: rejected
// @witness: Corpus.Strings.SpanNullStart.Tail(null, 1)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SpanNullStart
{
    public static int Tail(string? s, int k)
    {
        Spec.Requires(k >= 0, "A start.");
        Spec.Ensures<int>(r => r == 0, "Claims an empty span for any start.");
        return s.AsSpan(k).Length;
    }
}
