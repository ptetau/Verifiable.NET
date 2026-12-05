// The span of a null string is empty, not an error, so IsEmpty is true for null as well as for "".
// @expect: rejected
// @witness: Corpus.Strings.SpanNullIsEmpty.Empty(null)
using System;
using Verifiable.Contracts;

namespace Corpus.Strings;

[Verifiable]
public static class SpanNullIsEmpty
{
    public static bool Empty(string? s)
    {
        Spec.Ensures<bool>(r => r == (s != null && s.Length == 0), "Wrong: null is empty too.");
        return s.AsSpan().IsEmpty;
    }
}
